using Ecosys.Finance.Domain.Banking;
using Ecosys.Finance.Domain.Common;
using Ecosys.Finance.Domain.Journals;
using Ecosys.Finance.Infrastructure.Persistence;
using Ecosys.Finance.Infrastructure.Tenancy;
using Microsoft.EntityFrameworkCore;

namespace Ecosys.Finance.Infrastructure.Services.Banking;

/// <summary>Transfers between own accounts and direct cashbook entries. Both post at once and are voided by reversal.</summary>
public sealed class CashService(
    FinanceDbContext db,
    CompanyContext companies,
    BankAccountService banks,
    JournalLineResolver resolver,
    TaxService taxes,
    PostingEngine posting,
    DocumentNumbering numbering,
    ICurrentUser user,
    TimeProvider clock)
{
    public const string SourceSystem = "CASH";

    public async Task<List<BankTransfer>> ListTransfersAsync(Guid companyId, DateOnly? from, DateOnly? to, CancellationToken ct)
    {
        await companies.EnsureExistsAsync(companyId, ct);
        var query = db.BankTransfers.AsNoTracking().Where(t => t.CompanyId == companyId);
        if (from is { } f) query = query.Where(t => t.Date >= f);
        if (to is { } t2) query = query.Where(t => t.Date <= t2);
        return await query.OrderByDescending(t => t.Date).ThenByDescending(t => t.CreatedAt).Take(500).ToListAsync(ct);
    }

    public async Task<BankTransfer> TransferAsync(Guid companyId, TransferRequest request, CancellationToken ct)
    {
        var company = await companies.GetAsync(companyId, ct);
        var from = await banks.GetAsync(companyId, request.FromBankAccountId, ct);
        var to = await banks.GetAsync(companyId, request.ToBankAccountId, ct);
        var currencies = await companies.CurrenciesAsync(company, ct);
        var fromRate = request.FromRate ?? await resolver.ExchangeRateAsync(company, from.CurrencyCode, request.Date, ct);
        var toRate = request.ToRate ?? await resolver.ExchangeRateAsync(company, to.CurrencyCode, request.Date, ct);
        var toAmount = request.ToAmount
            ?? (from.CurrencyCode == to.CurrencyCode
                ? request.Amount
                : Money.Round(request.Amount * fromRate / toRate, currencies.DecimalsOf(to.CurrencyCode)));

        var transfer = BankTransfer.Create(from, to, request.Date, request.Amount, toAmount, fromRate, toRate, request.Reference,
            request.Description, user.UserId, clock.GetUtcNow(), currencies.DecimalsOf(from.CurrencyCode), currencies.DecimalsOf(to.CurrencyCode));
        db.BankTransfers.Add(transfer);

        await posting.ExecuteInTransactionAsync(async () =>
        {
            var number = await numbering.NextAsync(company.TenantId, companyId, transfer.Date, DocumentNumbering.BankTransfer, ct);
            var journal = await posting.PostDocumentAsync(company, new DocumentPosting(SourceSystem, number, $"cash:transfer:{transfer.Id}",
                transfer.Date, $"Transfer {number} {from.Code} to {to.Code}", transfer.Reference ?? number,
                transfer.BuildJournal(from, to, company.BaseCurrency, currencies.BaseDecimals, company.ExchangeGainLossAccountId)), ct);
            transfer.MarkPosted(number, journal.Id);
            await db.SaveChangesAsync(ct);
        }, ct);
        return transfer;
    }

    public async Task<BankTransfer> VoidTransferAsync(Guid companyId, Guid transferId, VoidCashRequest request, CancellationToken ct)
    {
        var company = await companies.GetAsync(companyId, ct);
        var transfer = await db.BankTransfers.SingleOrDefaultAsync(t => t.Id == transferId && t.CompanyId == companyId, ct)
            ?? throw new NotFoundException("Transfer", transferId);
        var date = request.Date ?? transfer.Date;
        transfer.Void(user.UserId, request.Reason, date);
        await ReverseAsync(company, transfer.JournalId!.Value, date, $"Void {transfer.Number}: {request.Reason}", ct);
        return transfer;
    }

    public async Task<List<CashbookEntry>> ListEntriesAsync(Guid companyId, Guid? bankAccountId, DateOnly? from, DateOnly? to, CancellationToken ct)
    {
        await companies.EnsureExistsAsync(companyId, ct);
        var query = db.CashbookEntries.AsNoTracking().Include(e => e.Lines).Where(e => e.CompanyId == companyId);
        if (bankAccountId is { } b) query = query.Where(e => e.BankAccountId == b);
        if (from is { } f) query = query.Where(e => e.Date >= f);
        if (to is { } t) query = query.Where(e => e.Date <= t);
        return await query.OrderByDescending(e => e.Date).ThenByDescending(e => e.CreatedAt).Take(500).ToListAsync(ct);
    }

    public async Task<CashbookEntry> GetEntryAsync(Guid companyId, Guid entryId, CancellationToken ct) =>
        await db.CashbookEntries.Include(e => e.Lines).SingleOrDefaultAsync(e => e.Id == entryId && e.CompanyId == companyId, ct)
        ?? throw new NotFoundException("Cashbook entry", entryId);

    public async Task<CashbookEntry> CreateEntryAsync(Guid companyId, CashbookEntryRequest request, CancellationToken ct)
    {
        var company = await companies.GetAsync(companyId, ct);
        var bank = await banks.GetAsync(companyId, request.BankAccountId, ct);
        var currencies = await companies.CurrenciesAsync(company, ct);
        var rate = request.ExchangeRate ?? await resolver.ExchangeRateAsync(company, bank.CurrencyCode, request.Date, ct);
        var lines = (request.Lines ?? []).Select(l => new CashbookLineSpec(l.AccountId, l.Description, l.Amount, l.TaxCodeId, l.BranchId, l.Dimensions)).ToList();

        await resolver.ValidateAsync(companyId, lines.Select(l => new LineCheck(l.AccountId, bank.CurrencyCode, l.BranchId, l.Dimensions)), JournalType.System, ct);
        var ids = lines.Select(l => l.AccountId).ToList();
        if (await db.Accounts.AsNoTracking().Where(a => ids.Contains(a.Id) && a.IsControlAccount).Select(a => a.Code).FirstOrDefaultAsync(ct) is { } control)
            throw new DomainException("control_account", $"Account {control} is a control account. Use a receipt or payment instead.");
        var taxCodes = await taxes.LoadAsync(companyId, lines.Select(l => l.TaxCodeId).OfType<Guid>(), ct);

        var entry = CashbookEntry.Create(bank, request.Direction, request.Date, rate, request.Reference, request.Description, lines, taxCodes,
            currencies.DecimalsOf(bank.CurrencyCode), user.UserId, clock.GetUtcNow());
        await PostEntryAsync(company, bank, entry, taxCodes, ct);
        return entry;
    }

    /// <summary>Posts an entry inside the caller's transaction, if any.</summary>
    internal async Task PostEntryAsync(Domain.Setup.Company company, BankAccount bank, CashbookEntry entry,
        IReadOnlyDictionary<Guid, Domain.Tax.TaxCode> taxCodes, CancellationToken ct)
    {
        db.CashbookEntries.Add(entry);
        await posting.ExecuteInTransactionAsync(async () =>
        {
            var number = await numbering.NextAsync(company.TenantId, company.Id, entry.Date, DocumentNumbering.CashbookEntry, ct);
            var journal = await posting.PostDocumentAsync(company, new DocumentPosting(SourceSystem, number, $"cash:entry:{entry.Id}",
                entry.Date, $"{entry.Direction} {number} {bank.Code}: {entry.Description}", entry.Reference ?? number,
                entry.BuildJournal(bank, taxCodes)), ct);
            entry.MarkPosted(number, journal.Id);
            await db.SaveChangesAsync(ct);
        }, ct);
    }

    public async Task<CashbookEntry> VoidEntryAsync(Guid companyId, Guid entryId, VoidCashRequest request, CancellationToken ct)
    {
        var company = await companies.GetAsync(companyId, ct);
        var entry = await GetEntryAsync(companyId, entryId, ct);
        var date = request.Date ?? entry.Date;
        entry.Void(user.UserId, request.Reason, date);
        await ReverseAsync(company, entry.JournalId!.Value, date, $"Void {entry.Number}: {request.Reason}", ct);
        return entry;
    }

    private async Task ReverseAsync(Domain.Setup.Company company, Guid journalId, DateOnly date, string reason, CancellationToken ct)
    {
        await posting.ExecuteInTransactionAsync(async () =>
        {
            var journal = await db.JournalEntries.Include(j => j.Lines).SingleAsync(j => j.Id == journalId, ct);
            await posting.ReverseCoreAsync(company, journal, new ReverseJournalRequest(date, reason), ct);
            await db.SaveChangesAsync(ct);
        }, ct);
    }
}
