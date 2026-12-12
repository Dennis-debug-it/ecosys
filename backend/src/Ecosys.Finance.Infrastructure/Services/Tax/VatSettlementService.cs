using Ecosys.Finance.Domain.Common;
using Ecosys.Finance.Domain.Tax;
using Ecosys.Finance.Domain.Trade;
using Ecosys.Finance.Infrastructure.Persistence;
using Ecosys.Finance.Infrastructure.Persistence.Configurations;
using Ecosys.Finance.Infrastructure.Reporting;
using Ecosys.Finance.Infrastructure.Tenancy;
using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace Ecosys.Finance.Infrastructure.Services.Tax;

/// <summary>Settles a VAT period. Date defaults to the last day of the period.</summary>
public sealed record VatSettlementRequest(DateOnly From, DateOnly To, Guid PayableAccountId, DateOnly? Date = null);

/// <summary>Reverses a settlement so the period can be settled again. Date defaults to the settlement's own date.</summary>
public sealed record ReverseVatSettlementRequest(string Reason, DateOnly? Date = null);

/// <summary>
/// Posts the journal that clears a VAT period: each output VAT account is debited, and each input VAT account and the
/// withholding VAT recoverable account credited, by what the return and withholding register declare for the period.
/// The net goes to the payable account the user picks (in the Kenyan template, 2205 VAT payable to KRA). The VAT
/// return's ledger check leaves these journals out, so it keeps comparing the period's own postings with the return.
/// </summary>
public sealed class VatSettlementService(
    FinanceDbContext db,
    CompanyContext companies,
    TaxReports reports,
    PostingEngine posting,
    JournalService journals,
    ICurrentUser user,
    TimeProvider clock)
{
    public const string SourceSystem = "TAX";

    public async Task<List<VatSettlement>> ListAsync(Guid companyId, DateOnly? from, DateOnly? to, CancellationToken ct)
    {
        await companies.EnsureExistsAsync(companyId, ct);
        return await db.VatSettlements.AsNoTracking()
            .Where(s => s.CompanyId == companyId && (to == null || s.PeriodFrom <= to) && (from == null || s.PeriodTo >= from))
            .OrderByDescending(s => s.PeriodFrom).ThenByDescending(s => s.SettledAt)
            .Take(500)
            .ToListAsync(ct);
    }

    public async Task<VatSettlement> GetAsync(Guid companyId, Guid id, CancellationToken ct) =>
        await db.VatSettlements.AsNoTracking().SingleOrDefaultAsync(s => s.Id == id && s.CompanyId == companyId, ct)
        ?? throw new NotFoundException("VAT settlement", id);

    public async Task<VatSettlement> SettleAsync(Guid companyId, VatSettlementRequest request, CancellationToken ct)
    {
        await companies.EnsureExistsAsync(companyId, ct);
        // Checks the dates before any work.
        _ = new VatSettlement(companyId, request.From, request.To, request.Date ?? request.To, 0m, 0m, 0m, request.PayableAccountId, user.UserId, clock.GetUtcNow());

        var codes = await db.TaxCodes.AsNoTracking().Where(t => t.CompanyId == companyId).ToListAsync(ct);
        var taxAccounts = codes.SelectMany(t => new[] { t.SalesAccountId, t.PurchaseAccountId }).OfType<Guid>().ToHashSet();
        if (taxAccounts.Contains(request.PayableAccountId))
            throw new DomainException("validation", "Pick a VAT payable account that is not one of the tax codes' own accounts.");
        await EnsureNotSettledAsync(companyId, request.From, request.To, ct);

        var vat = await reports.VatReturnAsync(companyId, request.From, request.To, ct);
        var withholdings = await reports.WithholdingRegisterAsync(companyId, request.From, request.To, ct);

        // Per account, the amount to clear as a credit (negative clears a debit balance).
        var clear = new Dictionary<Guid, (decimal Amount, string Description)>();
        void Clear(Guid? account, decimal amount, string description, string code)
        {
            if (amount == 0) return;
            if (account is not { } id)
                throw new DomainException("tax_account_missing", $"Tax code {code} has no account for {description.ToLowerInvariant()}, so its VAT cannot be settled.");
            clear[id] = clear.TryGetValue(id, out var existing) ? (existing.Amount + amount, existing.Description) : (amount, description);
        }
        foreach (var l in vat.Sales)
            Clear(codes.Single(t => t.Id == l.TaxCodeId).SalesAccountId, -l.Vat, "Output VAT", l.Code);
        foreach (var l in vat.Purchases.Where(l => l.Treatment != VatTreatment.Exempt))
            Clear(codes.Single(t => t.Id == l.TaxCodeId).PurchaseAccountId, l.Vat, "Input VAT", l.Code);
        var credits = withholdings.Rows.Where(w => w.Ledger == TradeLedger.Receivables && w.Kind == TaxKind.WithholdingVat).ToList();
        foreach (var g in credits.GroupBy(w => w.TaxCode))
            Clear(codes.Single(t => t.Code == g.Key).SalesAccountId, g.Sum(w => w.BaseAmount), "Withholding VAT credits", g.Key);

        var creditsTotal = credits.Sum(w => w.BaseAmount);
        if (creditsTotal != vat.WithholdingVatCredits)
            throw new InvalidOperationException("The withholding register and the VAT return disagree on withholding VAT credits.");
        if (vat.OutputVat == 0 && vat.InputVat == 0 && creditsTotal == 0)
            throw new DomainException("nothing_to_settle", $"There is no VAT to settle between {request.From:yyyy-MM-dd} and {request.To:yyyy-MM-dd}.");

        var settlement = new VatSettlement(companyId, request.From, request.To, request.Date ?? request.To, vat.OutputVat, vat.InputVat, creditsTotal,
            request.PayableAccountId, user.UserId, clock.GetUtcNow());
        var lines = clear.Where(c => c.Value.Amount != 0).OrderBy(c => c.Value.Description, StringComparer.Ordinal)
            .Select(c => new JournalLineRequest(c.Key, c.Value.Amount < 0 ? -c.Value.Amount : 0m, c.Value.Amount > 0 ? c.Value.Amount : 0m,
                Description: c.Value.Description))
            .ToList();
        var net = settlement.NetVatPayable;
        if (net != 0)
            lines.Add(new JournalLineRequest(request.PayableAccountId, net < 0 ? -net : 0m, net > 0 ? net : 0m,
                Description: net > 0 ? "VAT payable to KRA" : "VAT credit carried forward"));

        var period = $"{request.From:dd MMM} to {request.To:dd MMM yyyy}";
        try
        {
            await posting.ExecuteInTransactionAsync(async () =>
            {
                await EnsureNotSettledAsync(companyId, request.From, request.To, ct);
                var (journal, _) = await posting.PostSystemAsync(companyId, new SystemPostingRequest($"vat-settlement:{settlement.Id}", SourceSystem,
                    $"VAT {request.From:yyyy-MM-dd}", settlement.Date, $"VAT settlement, {period}", "VAT", lines), ct);
                settlement.Posted(journal.Id);
                db.VatSettlements.Add(settlement);
                await db.SaveChangesAsync(ct);
            }, ct);
        }
        catch (DbUpdateException ex) when (ex.InnerException is PostgresException { SqlState: PostgresErrorCodes.UniqueViolation } pg
                                           && pg.ConstraintName == VatSettlementConfiguration.IndexName)
        {
            throw new ConflictException("already_settled", $"VAT for the period starting {request.From:yyyy-MM-dd} has already been settled.");
        }
        return settlement;
    }

    public async Task<VatSettlement> ReverseAsync(Guid companyId, Guid id, ReverseVatSettlementRequest request, CancellationToken ct)
    {
        var company = await companies.GetAsync(companyId, ct);
        var settlement = await db.VatSettlements.SingleOrDefaultAsync(s => s.Id == id && s.CompanyId == companyId, ct)
                         ?? throw new NotFoundException("VAT settlement", id);
        if (settlement.IsReversed) throw new ConflictException("already_reversed", "This VAT settlement has already been reversed.");
        if (string.IsNullOrWhiteSpace(request.Reason)) throw new DomainException("validation", "A reason is required.");
        var journal = await journals.GetAsync(companyId, settlement.JournalId!.Value, ct);
        await posting.ExecuteInTransactionAsync(async () =>
        {
            var reversal = await posting.ReverseCoreAsync(company, journal,
                new ReverseJournalRequest(request.Date ?? settlement.Date, $"VAT settlement reversed: {request.Reason.Trim()}"), ct);
            settlement.Reversed(reversal.Id, request.Reason);
            await db.SaveChangesAsync(ct);
        }, ct);
        return settlement;
    }

    private async Task EnsureNotSettledAsync(Guid companyId, DateOnly from, DateOnly to, CancellationToken ct)
    {
        var existing = await db.VatSettlements.AsNoTracking()
            .Where(s => s.CompanyId == companyId && s.ReversalJournalId == null && s.PeriodFrom <= to && from <= s.PeriodTo)
            .OrderBy(s => s.PeriodFrom).FirstOrDefaultAsync(ct);
        if (existing is not null)
            throw new ConflictException("already_settled",
                $"VAT for {existing.PeriodFrom:yyyy-MM-dd} to {existing.PeriodTo:yyyy-MM-dd} is already settled. Reverse that settlement first.");
    }
}
