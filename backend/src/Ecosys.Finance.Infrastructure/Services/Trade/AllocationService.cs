using Ecosys.Finance.Domain.Common;
using Ecosys.Finance.Domain.Setup;
using Ecosys.Finance.Domain.Trade;
using Ecosys.Finance.Infrastructure.Persistence;
using Ecosys.Finance.Infrastructure.Tenancy;
using Microsoft.EntityFrameworkCore;

namespace Ecosys.Finance.Infrastructure.Services.Trade;

/// <summary>
/// Matches receipts, payments and credit notes to invoices and bills, posting any realised exchange
/// difference, and undoes allocations. Each allocation changes both documents, whose row versions stop two
/// people allocating the same money at once.
/// </summary>
public sealed class AllocationService(
    FinanceDbContext db,
    CompanyContext companies,
    PostingEngine posting,
    ICurrentUser user,
    TimeProvider clock)
{
    public async Task<List<Allocation>> ListForDocumentAsync(Guid companyId, TradeLedger ledger, Guid documentId, CancellationToken ct)
    {
        await companies.EnsureExistsAsync(companyId, ct);
        return await db.Allocations.AsNoTracking()
            .Where(a => a.CompanyId == companyId && a.Ledger == ledger && (a.SourceId == documentId || a.TargetDocumentId == documentId))
            .OrderBy(a => a.CreatedAt).ToListAsync(ct);
    }

    /// <summary>Allocates an unallocated part of a posted receipt or payment.</summary>
    public async Task<Allocation> AllocateSettlementAsync(Guid companyId, TradeLedger ledger, Guid settlementId, AllocateRequest request, CancellationToken ct)
    {
        var company = await companies.GetAsync(companyId, ct);
        var source = await db.Settlements.SingleOrDefaultAsync(s => s.Id == settlementId && s.CompanyId == companyId && s.Ledger == ledger, ct)
            ?? throw new NotFoundException(TradeNaming.SettlementName(ledger), settlementId);
        var target = await TargetAsync(companyId, ledger, request.TargetDocumentId, ct);
        var date = request.Date ?? Later(source.Date, target.Date);

        Allocation allocation = null!;
        await posting.ExecuteInTransactionAsync(async () =>
        {
            allocation = await ApplyAsync(company, source, target, request.Amount, date, ct);
            await db.SaveChangesAsync(ct);
        }, ct);
        return allocation;
    }

    /// <summary>Allocates an unallocated part of a posted credit note.</summary>
    public async Task<Allocation> AllocateCreditNoteAsync(Guid companyId, TradeLedger ledger, Guid creditNoteId, AllocateRequest request, CancellationToken ct)
    {
        var company = await companies.GetAsync(companyId, ct);
        var source = await db.TradeDocuments.SingleOrDefaultAsync(d => d.Id == creditNoteId && d.CompanyId == companyId && d.Ledger == ledger
            && d.Kind == TradeDocumentKind.CreditNote, ct)
            ?? throw new NotFoundException("Credit note", creditNoteId);
        var target = await TargetAsync(companyId, ledger, request.TargetDocumentId, ct);
        var date = request.Date ?? Later(source.Date, target.Date);

        Allocation allocation = null!;
        await posting.ExecuteInTransactionAsync(async () =>
        {
            allocation = await ApplyAsync(company, source, target, request.Amount, date, ct);
            await db.SaveChangesAsync(ct);
        }, ct);
        return allocation;
    }

    /// <summary>Undoes an allocation and reverses its exchange difference journal, if any.</summary>
    public async Task<Allocation> ReverseAsync(Guid companyId, TradeLedger ledger, Guid allocationId, ReverseAllocationRequest request, CancellationToken ct)
    {
        var company = await companies.GetAsync(companyId, ct);
        var allocation = await db.Allocations.SingleOrDefaultAsync(a => a.Id == allocationId && a.CompanyId == companyId && a.Ledger == ledger, ct)
            ?? throw new NotFoundException("Allocation", allocationId);
        var target = await db.TradeDocuments.SingleAsync(d => d.Id == allocation.TargetDocumentId, ct);
        var date = request.Date ?? allocation.Date;

        await posting.ExecuteInTransactionAsync(async () =>
        {
            if (allocation.SourceType == AllocationSource.Settlement)
                allocation.Reverse(await db.Settlements.SingleAsync(s => s.Id == allocation.SourceId, ct), target, date, user.UserId, clock.GetUtcNow());
            else
                allocation.Reverse(await db.TradeDocuments.SingleAsync(d => d.Id == allocation.SourceId, ct), target, date, user.UserId, clock.GetUtcNow());

            if (allocation.ExchangeJournalId is { } journalId)
            {
                var journal = await db.JournalEntries.Include(j => j.Lines).SingleAsync(j => j.Id == journalId, ct);
                await posting.ReverseCoreAsync(company, journal, new ReverseJournalRequest(date, "Allocation reversed"), ct);
            }
            await db.SaveChangesAsync(ct);
        }, ct);
        return allocation;
    }

    /// <summary>Applies an allocation inside the caller's transaction. The caller saves.</summary>
    internal async Task<Allocation> ApplyAsync(Company company, Settlement source, TradeDocument target, decimal amount, DateOnly date, CancellationToken ct)
    {
        var baseDecimals = (await companies.CurrenciesAsync(company, ct)).BaseDecimals;
        var allocation = Allocation.Apply(source, target, amount, date, baseDecimals, user.UserId, clock.GetUtcNow());
        await PostExchangeAsync(company, allocation, target, ct);
        return allocation;
    }

    internal async Task<Allocation> ApplyAsync(Company company, TradeDocument creditNote, TradeDocument target, decimal amount, DateOnly date, CancellationToken ct)
    {
        var baseDecimals = (await companies.CurrenciesAsync(company, ct)).BaseDecimals;
        var allocation = Allocation.Apply(creditNote, target, amount, date, baseDecimals, user.UserId, clock.GetUtcNow());
        await PostExchangeAsync(company, allocation, target, ct);
        return allocation;
    }

    internal static DateOnly Later(DateOnly a, DateOnly b) => a > b ? a : b;

    private async Task PostExchangeAsync(Company company, Allocation allocation, TradeDocument target, CancellationToken ct)
    {
        db.Allocations.Add(allocation);
        if (allocation.ExchangeDifference == 0) return;

        var exchangeAccount = company.ExchangeGainLossAccountId
            ?? throw new DomainException("exchange_account_missing", "Set the company's exchange gain or loss account before allocating foreign-currency documents.");
        var lines = allocation.ExchangeJournal(target.ControlAccountId!.Value, exchangeAccount, company.BaseCurrency);
        var journal = await posting.PostDocumentAsync(company, new DocumentPosting(
            allocation.Ledger.SourceSystem(), $"Allocation to {target.Number}", TradeNaming.AllocationKey(allocation),
            allocation.Date, $"Realised exchange difference on {target.Number}", target.Number, lines), ct);
        allocation.SetExchangeJournal(journal.Id);
    }

    private async Task<TradeDocument> TargetAsync(Guid companyId, TradeLedger ledger, Guid documentId, CancellationToken ct) =>
        await db.TradeDocuments.SingleOrDefaultAsync(d => d.Id == documentId && d.CompanyId == companyId && d.Ledger == ledger, ct)
        ?? throw new NotFoundException("Document", documentId);
}
