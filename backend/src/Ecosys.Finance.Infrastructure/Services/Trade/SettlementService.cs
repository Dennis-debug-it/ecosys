using Ecosys.Finance.Domain.Approvals;
using Ecosys.Finance.Domain.Common;
using Ecosys.Finance.Domain.Ledger;
using Ecosys.Finance.Domain.Setup;
using Ecosys.Finance.Domain.Tax;
using Ecosys.Finance.Domain.Trade;
using Ecosys.Finance.Infrastructure.Persistence;
using Ecosys.Finance.Infrastructure.Tenancy;
using Microsoft.EntityFrameworkCore;

namespace Ecosys.Finance.Infrastructure.Services.Trade;

/// <summary>
/// Customer receipts and supplier payments. A receipt is posted as soon as it is recorded, because the money
/// has already arrived. A payment is prepared, submitted and approved by someone else within their limit.
/// </summary>
public sealed class SettlementService(
    FinanceDbContext db,
    CompanyContext companies,
    JournalLineResolver resolver,
    PostingEngine posting,
    DocumentNumbering numbering,
    ApprovalPolicy approvals,
    AllocationService allocations,
    TradeDocumentService documents,
    ICurrentUser user,
    TimeProvider clock,
    Messaging.Notifier notifier)
{
    public async Task<(List<Settlement> Items, int Total)> ListAsync(Guid companyId, TradeLedger ledger, Guid? partyId, DocumentStatus? status,
        DateOnly? from, DateOnly? to, int page, int pageSize, CancellationToken ct)
    {
        await companies.EnsureExistsAsync(companyId, ct);
        var query = db.Settlements.AsNoTracking().Where(s => s.CompanyId == companyId && s.Ledger == ledger);
        if (partyId is { } p) query = query.Where(s => s.PartyId == p);
        if (status is { } st) query = query.Where(s => s.Status == st);
        if (from is { } f) query = query.Where(s => s.Date >= f);
        if (to is { } t) query = query.Where(s => s.Date <= t);

        pageSize = Math.Clamp(pageSize, 1, 200);
        page = Math.Max(page, 1);
        var total = await query.CountAsync(ct);
        var items = await query.OrderByDescending(s => s.Date).ThenByDescending(s => s.CreatedAt)
            .Skip((page - 1) * pageSize).Take(pageSize)
            .Include(s => s.Withholdings).Include(s => s.Lines.OrderBy(l => l.LineNumber)).ToListAsync(ct);
        return (items, total);
    }

    public async Task<Settlement> GetAsync(Guid companyId, TradeLedger ledger, Guid settlementId, CancellationToken ct) =>
        await db.Settlements.Include(s => s.Withholdings).Include(s => s.Lines.OrderBy(l => l.LineNumber))
            .SingleOrDefaultAsync(s => s.Id == settlementId && s.CompanyId == companyId && s.Ledger == ledger, ct)
        ?? throw new NotFoundException(TradeNaming.SettlementName(ledger), settlementId);

    /// <summary>Records a receipt and posts it, or drafts a payment for approval.</summary>
    public async Task<Settlement> CreateAsync(Guid companyId, TradeLedger ledger, SettlementRequest request, CancellationToken ct)
    {
        var company = await companies.GetAsync(companyId, ct);
        var settlement = await BuildAsync(company, ledger, request, ct);
        db.Settlements.Add(settlement);
        if (ledger == TradeLedger.Payables)
        {
            await db.SaveChangesAsync(ct);
            return settlement;
        }

        await PostCoreAsync(company, settlement, ct);
        return settlement;
    }

    public async Task DeleteDraftAsync(Guid companyId, TradeLedger ledger, Guid settlementId, CancellationToken ct)
    {
        var settlement = await GetAsync(companyId, ledger, settlementId, ct);
        if (settlement.Status != DocumentStatus.Draft)
            throw new DomainException("not_draft", "Only a draft can be deleted. Void a posted payment instead.");
        db.Settlements.Remove(settlement);
        await db.SaveChangesAsync(ct);
    }

    public async Task<Settlement> SubmitAsync(Guid companyId, TradeLedger ledger, Guid settlementId, CancellationToken ct)
    {
        var settlement = await GetAsync(companyId, ledger, settlementId, ct);
        settlement.Submit(user.UserId, clock.GetUtcNow());
        notifier.ToAudience(companyId, Messaging.Audiences.PayablesApprovers, "Approval", "Payment awaiting approval",
            $"{settlement.CurrencyCode} {settlement.CashAmount:#,##0.00}, submitted by {user.UserId}.", $"/payments/{settlement.Id}");
        await db.SaveChangesAsync(ct);
        return settlement;
    }

    public async Task<Settlement> ReturnToDraftAsync(Guid companyId, TradeLedger ledger, Guid settlementId, CancellationToken ct)
    {
        var settlement = await GetAsync(companyId, ledger, settlementId, ct);
        settlement.ReturnToDraft();
        notifier.ToUser(companyId, settlement.CreatedBy, "Approval", "Payment returned to you", $"Returned by {user.UserId}.", $"/payments/{settlement.Id}");
        await db.SaveChangesAsync(ct);
        return settlement;
    }

    /// <summary>Approves and posts a submitted supplier payment.</summary>
    public async Task<Settlement> PostAsync(Guid companyId, TradeLedger ledger, Guid settlementId, CancellationToken ct)
    {
        var company = await companies.GetAsync(companyId, ct);
        var settlement = await GetAsync(companyId, ledger, settlementId, ct);
        await PostCoreAsync(company, settlement, ct);
        return settlement;
    }

    public async Task<Settlement> VoidAsync(Guid companyId, TradeLedger ledger, Guid settlementId, VoidRequest request, CancellationToken ct)
    {
        var company = await companies.GetAsync(companyId, ct);
        var settlement = await GetAsync(companyId, ledger, settlementId, ct);
        var date = request.Date ?? settlement.Date;
        settlement.Void(user.UserId, request.Reason, date, clock.GetUtcNow());

        await posting.ExecuteInTransactionAsync(async () =>
        {
            var journal = await db.JournalEntries.Include(j => j.Lines).SingleAsync(j => j.Id == settlement.JournalId, ct);
            await posting.ReverseCoreAsync(company, journal, new ReverseJournalRequest(date, $"Void {settlement.Number}: {request.Reason}"), ct);
            await db.SaveChangesAsync(ct);
        }, ct);
        return settlement;
    }

    /// <summary>
    /// Drafts one payment per supplier for the posted bills due by a date, net of default withholding. Suppliers
    /// whose currency differs from the bank account's are skipped. Each payment then goes through approval.
    /// </summary>
    public async Task<List<Settlement>> PaymentRunAsync(Guid companyId, PaymentRunRequest request, CancellationToken ct)
    {
        var company = await companies.GetAsync(companyId, ct);
        var bank = await BankAccountAsync(companyId, request.BankAccountId, ct);
        var currency = bank.CurrencyCode ?? company.BaseCurrency;

        var query = db.TradeDocuments.AsNoTracking().Where(d => d.CompanyId == companyId && d.Ledger == TradeLedger.Payables
            && d.Kind != TradeDocumentKind.CreditNote && d.Status == DocumentStatus.Posted && d.AllocatedAmount < d.Total
            && d.DueDate <= request.DueOnOrBefore && d.CurrencyCode == currency);
        if (request.SupplierIds is { Count: > 0 } ids) query = query.Where(d => ids.Contains(d.PartyId));
        var due = await query.OrderBy(d => d.DueDate).ToListAsync(ct);

        // Bills already planned on unposted payments are left out, so a run never pays a bill twice.
        var planned = await db.Settlements.AsNoTracking()
            .Where(s => s.CompanyId == companyId && s.Ledger == TradeLedger.Payables && (s.Status == DocumentStatus.Draft || s.Status == DocumentStatus.Submitted))
            .SelectMany(s => s.Lines).Select(l => l.DocumentId).ToListAsync(ct);

        var payments = new List<Settlement>();
        foreach (var group in due.Where(d => !planned.Contains(d.Id)).GroupBy(d => d.PartyId))
        {
            var request1 = new SettlementRequest(group.Key, request.PaymentDate, request.BankAccountId, request.Method,
                Reference: $"Payment run {request.PaymentDate:yyyy-MM-dd}",
                Allocations: group.Select(d => new AllocationLineRequest(d.Id, d.Total - d.AllocatedAmount)).ToList());
            var party = await db.Parties.AsNoTracking().SingleAsync(p => p.Id == group.Key, ct);
            if (!party.IsActive) continue;
            payments.Add(await BuildAsync(company, TradeLedger.Payables, request1, ct));
        }

        db.Settlements.AddRange(payments);
        await db.SaveChangesAsync(ct);
        return payments;
    }

    private async Task PostCoreAsync(Company company, Settlement settlement, CancellationToken ct)
    {
        settlement.EnsureCanPost(user.UserId);
        var ledger = settlement.Ledger;
        var party = await documents.PartyAsync(company.Id, ledger, settlement.PartyId, ct);
        var currencies = await companies.CurrenciesAsync(company, ct);
        var baseAmount = Money.Round(settlement.Total * settlement.ExchangeRate, currencies.BaseDecimals);
        if (ledger == TradeLedger.Payables)
            await approvals.EnsureCanApproveAsync(company.Id, ApprovalDocumentType.SupplierPayment, user.UserId, baseAmount, company.BaseCurrency, ct, settlement.Id);

        await BankAccountAsync(company.Id, settlement.BankAccountId, ct);
        var taxCodes = await db.TaxCodes.AsNoTracking().Where(t => t.CompanyId == company.Id).ToDictionaryAsync(t => t.Id, ct);
        var targetIds = settlement.Lines.Select(l => l.DocumentId).ToList();
        var targets = await db.TradeDocuments.Where(d => targetIds.Contains(d.Id)).ToDictionaryAsync(d => d.Id, ct);

        await posting.ExecuteInTransactionAsync(async () =>
        {
            var number = await numbering.NextAsync(company.TenantId, company.Id, settlement.Date, TradeNaming.SettlementSeries(ledger), ct);
            var journal = await posting.PostDocumentAsync(company, new DocumentPosting(
                ledger.SourceSystem(), number, TradeNaming.SettlementKey(settlement), settlement.Date,
                $"{TradeNaming.SettlementName(ledger)} {number} {party.Name}", settlement.Reference ?? number,
                settlement.BuildJournal(party.ControlAccountId, taxCodes)), ct);
            settlement.MarkPosted(number, journal.Id, party.ControlAccountId, user.UserId, clock.GetUtcNow(), currencies.BaseDecimals);

            foreach (var line in settlement.Lines)
            {
                var target = targets[line.DocumentId];
                await allocations.ApplyAsync(company, settlement, target, line.Amount, AllocationService.Later(settlement.Date, target.Date), ct);
            }
            await db.SaveChangesAsync(ct);
        }, ct);
    }

    private async Task<Settlement> BuildAsync(Company company, TradeLedger ledger, SettlementRequest request, CancellationToken ct)
    {
        var party = await documents.PartyAsync(company.Id, ledger, request.PartyId, ct);
        var bank = await BankAccountAsync(company.Id, request.BankAccountId, ct);
        if ((bank.CurrencyCode ?? company.BaseCurrency) != party.CurrencyCode)
            throw new DomainException("validation", $"Account {bank.Code} is in {bank.CurrencyCode ?? company.BaseCurrency}; {party.Code} trades in {party.CurrencyCode}.");

        var decimals = (await companies.CurrenciesAsync(company, ct)).DecimalsOf(party.CurrencyCode);
        var rate = request.ExchangeRate ?? await resolver.ExchangeRateAsync(company, party.CurrencyCode, request.Date, ct);
        var planned = request.Allocations ?? [];

        var targetIds = planned.Select(a => a.DocumentId).ToList();
        var targets = await db.TradeDocuments.AsNoTracking().Include(d => d.Lines)
            .Where(d => d.CompanyId == company.Id && targetIds.Contains(d.Id)).ToDictionaryAsync(d => d.Id, ct);
        foreach (var a in planned)
        {
            var target = targets.TryGetValue(a.DocumentId, out var t) ? t : throw new NotFoundException("Document", a.DocumentId);
            if (target.Ledger != ledger || target.PartyId != party.Id || target.Kind == TradeDocumentKind.CreditNote || target.Status != DocumentStatus.Posted)
                throw new DomainException("validation", $"Document {target.Number ?? target.Id.ToString()} is not an open {(ledger == TradeLedger.Receivables ? "invoice" : "bill")} of {party.Code}.");
            if (a.Amount > target.Outstanding)
                throw new DomainException("over_allocation", $"{a.Amount} is more than the {target.Outstanding} outstanding on {target.Number}.");
        }

        var taxCodes = await db.TaxCodes.AsNoTracking().Where(t => t.CompanyId == company.Id).ToDictionaryAsync(t => t.Id, ct);
        var withholding = request.Withholdings?.Select(w => new WithholdingSpec(w.TaxCodeId, w.Amount, w.CertificateNumber)).ToList()
            ?? DefaultWithholding(company, party, planned, targets, taxCodes, request.Date, decimals);
        var cash = request.CashAmount
            ?? (planned.Count > 0
                ? planned.Sum(a => a.Amount) - withholding.Sum(w => w.Amount)
                : throw new DomainException("validation", "Give the cash amount, or the documents being settled."));

        var settlement = Settlement.CreateDraft(party, request.Date, bank.Id, rate, cash, request.Method, request.Reference,
            request.Description, user.UserId, clock.GetUtcNow(), decimals);
        settlement.SetWithholding(withholding, taxCodes, decimals);
        settlement.SetPlannedAllocations(planned.Select(a => new SettlementLineSpec(a.DocumentId, a.Amount)).ToList(), decimals);
        return settlement;
    }

    /// <summary>
    /// Withholding on the share of each document being settled. Withholding VAT is on the standard-rated net
    /// amount; withholding income tax is on the net amount of lines that carry it (or all lines, when the party
    /// has a default). Payables withhold VAT only when the company is an appointed agent.
    /// </summary>
    private static List<WithholdingSpec> DefaultWithholding(Company company, Party party, IReadOnlyList<AllocationLineRequest> planned,
        IReadOnlyDictionary<Guid, TradeDocument> targets, IReadOnlyDictionary<Guid, TaxCode> taxCodes, DateOnly date, int decimals)
    {
        var vatCode = party.Ledger == TradeLedger.Receivables
            ? party.WithholdingVatTaxCodeId
            : company.IsWithholdingVatAgent ? party.WithholdingVatTaxCodeId ?? company.WithholdingVatTaxCodeId : null;

        var bases = new Dictionary<Guid, decimal>();
        void Add(Guid code, decimal amount) => bases[code] = bases.GetValueOrDefault(code) + amount;

        foreach (var a in planned)
        {
            var document = targets[a.DocumentId];
            var share = a.Amount / document.Total;
            if (vatCode is { } v) Add(v, document.StandardRatedNet(taxCodes) * share);
            foreach (var line in document.Lines)
            {
                if ((line.WithholdingTaxCodeId ?? party.WithholdingIncomeTaxCodeId) is { } w) Add(w, line.NetAmount * share);
            }
        }

        return bases
            .Select(b => new WithholdingSpec(b.Key, taxCodes[b.Key].Calculate(b.Value, date, decimals)))
            .Where(w => w.Amount > 0)
            .ToList();
    }

    private async Task<Account> BankAccountAsync(Guid companyId, Guid accountId, CancellationToken ct)
    {
        var account = await db.Accounts.AsNoTracking().SingleOrDefaultAsync(a => a.Id == accountId && a.CompanyId == companyId, ct)
            ?? throw new NotFoundException("Account", accountId);
        if (account.Category != AccountCategory.CashAndBank || !account.IsPostable || !account.IsActive || account.IsControlAccount)
            throw new DomainException("validation", $"Account {account.Code} is not an active cash or bank account.");
        return account;
    }
}
