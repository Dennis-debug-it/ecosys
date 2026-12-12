using Ecosys.Finance.Domain.Assets;
using Ecosys.Finance.Domain.Commitments;
using Ecosys.Finance.Domain.Common;
using Ecosys.Finance.Domain.Dimensions;
using Ecosys.Finance.Domain.Integration;
using Ecosys.Finance.Domain.Journals;
using Ecosys.Finance.Domain.Ledger;
using Ecosys.Finance.Domain.Setup;
using Ecosys.Finance.Domain.Trade;
using Ecosys.Finance.Infrastructure.Services.Planning;
using Ecosys.Finance.Infrastructure.Services.Trade;
using Microsoft.EntityFrameworkCore;

namespace Ecosys.Finance.Infrastructure.Services.Integration;

/// <summary>
/// An accepted quotation (CRM, customer by CRM id) or an approved purchase order (Procurement, supplier by Procurement id).
/// Sending the same number again revises it. Lines may name an account and dimensions, so committed cost lands in the right
/// project and budget line. The currency defaults to the party's.
/// </summary>
public sealed record CommitmentPayload(string Number, string PartyId, DateOnly Date, List<DocumentLinePayload> Lines, string? Currency = null,
    string? Description = null);

/// <summary>Closes or cancels a quotation or purchase order by its number.</summary>
public sealed record CommitmentStatusPayload(string Number, string? Reason = null);

/// <summary>A bill being paid, by the supplier's invoice number (the bill's reference) and the amount allocated to it.</summary>
public sealed record PaidBillPayload(string Reference, decimal Amount);

/// <summary>
/// A supplier payment from Procurement. It arrives as a draft payment for finance to approve and post, allocated to the
/// supplier's posted bills. Withholding tax is calculated as for any payment.
/// </summary>
public sealed record PaymentPayload(string PaymentId, string SupplierId, DateOnly Date, string BankAccountCode, List<PaidBillPayload> Bills,
    PaymentMethod? Method = null, string? Reference = null, string? Description = null);

/// <summary>
/// Billing for a work order (ServiceOps), a contract period (ServiceOps) or a milestone (Projects). The customer is named by
/// CRM id or customer code. Every line is tagged to the project, contract or work order unless it names another; lines with
/// no account go to services revenue (or the account mapped for key <c>revenue</c>).
/// </summary>
public sealed record BillingPayload(string ProjectCode, DateOnly Date, List<DocumentLinePayload> Lines, string? CustomerId = null, string? CustomerCode = null,
    DateOnly? DueDate = null, string? Reference = null, string? Description = null, string? QuotationNumber = null);

public enum CostType
{
    Labour,
    Materials,
    Transport,
    Subcontract,
    Maintenance,
    Other,
}

/// <summary>A cost of a job, in base currency. Without an account, the cost type picks the debit and credit accounts.</summary>
public sealed record CostLinePayload(CostType Type, decimal Amount, string Description, string? AccountCode = null, string? Account = null,
    string? CreditAccountCode = null, string? ProjectCode = null, string? CostCentreCode = null, string? DepartmentCode = null, string? BranchCode = null,
    string? AssetTag = null);

/// <summary>
/// Costs of a work order or project from ServiceOps, CMMS or Projects. Lines are tagged to the header's work order or project
/// unless they name another. For maintenance, each line's asset (by tag or asset number, defaulting to the header's) gets the
/// cost linked to it, and lines with no dimensions take the asset's.
/// </summary>
public sealed record CostsPayload(string Reference, DateOnly Date, List<CostLinePayload> Lines, string? ProjectCode = null, string? AssetTag = null,
    string? Description = null);

/// <summary>An approved project budget from Projects: the cost budget, and the contract value when it changed.</summary>
public sealed record ProjectBudgetPayload(string Code, decimal EstimatedTotalCost, decimal? ContractValue = null, string? Revision = null);

public sealed partial class IntegrationAdapters
{
    /// <summary>
    /// Default accounts for each cost type in the Kenya chart: debit, then credit. Each can be remapped per source with the
    /// keys <c>costs.{type}</c> and <c>costs.{type}.credit</c>.
    /// Labour moves payroll cost already posted to salaries into direct labour on the job. Materials come out of inventory.
    /// The rest are accrued until the supplier's bill arrives; code that bill to accrued expenses so the cost is not counted twice.
    /// </summary>
    private static readonly Dictionary<CostType, (string Debit, string Credit)> CostDefaults = new()
    {
        [CostType.Labour] = ("5200", "6100"),
        [CostType.Materials] = ("5100", "1300"),
        [CostType.Transport] = ("6700", "2300"),
        [CostType.Subcontract] = ("5200", "2300"),
        [CostType.Maintenance] = ("6800", "2300"),
        [CostType.Other] = ("", "2300"),
    };

    // ---- Quotations and purchase orders

    private async Task<AdapterOutcome> UpsertCommitmentAsync(Company company, IntegrationEvent e, CommitmentKind kind, CancellationToken ct)
    {
        var p = Read<CommitmentPayload>(e);
        if (string.IsNullOrWhiteSpace(p.Number)) throw new DomainException("invalid_payload", "The payload has no number.");
        if (p.Lines is not { Count: > 0 }) throw new DomainException("invalid_payload", "The payload has no lines.");
        var ledger = kind == CommitmentKind.SalesOrder ? TradeLedger.Receivables : TradeLedger.Payables;
        var party = await PartyAsync(company, e.Source, ledger, p.PartyId, ct);
        var currency = (p.Currency ?? party.CurrencyCode).ToUpperInvariant();
        if (currency != party.CurrencyCode)
            throw new DomainException("currency_mismatch", $"{ledger.PartyName()} {party.Code} is kept in {party.CurrencyCode}; the order is in {currency}.");
        var rate = await resolver.ExchangeRateAsync(company, currency, p.Date, ct);

        var refs = await RefsAsync(company, ct);
        var lines = new List<CommitmentLine>();
        for (var i = 0; i < p.Lines.Count; i++)
        {
            var l = p.Lines[i];
            Guid? account = l.AccountCode is null && l.Account is null ? null : await LineAccountAsync(company, e.Source, l.AccountCode, l.Account, i, ct);
            var dims = refs.Dimensions(l.CostCentreCode, l.DepartmentCode, l.ProjectCode);
            lines.Add(new CommitmentLine(l.Description, LineNet(l), account, dims.CostCentreId, dims.DepartmentId, dims.ProjectId));
        }

        var number = p.Number.Trim();
        var now = clock.GetUtcNow();
        var existing = await db.Commitments.SingleOrDefaultAsync(c => c.CompanyId == company.Id && c.Kind == kind && c.Source == e.Source && c.Number == number, ct);
        if (existing is null)
        {
            existing = Commitment.Create(company.Id, kind, e.Source, number, party.Id, p.Date, currency, rate, p.Description, lines, now);
            db.Commitments.Add(existing);
        }
        else
        {
            if (existing.PartyId != party.Id)
                throw new ConflictException("commitment_party", $"{existing.Label} {number} belongs to another {ledger.PartyName().ToLowerInvariant()}.");
            existing.Revise(p.Date, rate, p.Description, lines, now);
        }
        await db.SaveChangesAsync(ct);
        return new AdapterOutcome(kind.ToString(), existing.Id);
    }

    private async Task<AdapterOutcome> CloseCommitmentAsync(Company company, IntegrationEvent e, CommitmentKind kind, CommitmentStatus status, CancellationToken ct)
    {
        var p = Read<CommitmentStatusPayload>(e);
        var commitment = await CommitmentAsync(company, kind, e.Source, p.Number, ct);
        commitment.Close(status, p.Reason, clock.GetUtcNow());
        await db.SaveChangesAsync(ct);
        return new AdapterOutcome(kind.ToString(), commitment.Id);
    }

    private async Task<Commitment> CommitmentAsync(Company company, CommitmentKind kind, string source, string number, CancellationToken ct)
    {
        var trimmed = number.Trim();
        return await db.Commitments.SingleOrDefaultAsync(c => c.CompanyId == company.Id && c.Kind == kind && c.Source == source && c.Number == trimmed, ct)
            ?? throw new DomainException("mapping_missing",
                $"No {(kind == CommitmentKind.SalesOrder ? "quotation" : "purchase order")} {trimmed} from {source}; send its approval event first.");
    }

    /// <summary>
    /// Records what a document or goods received note used of a commitment. Using more than ordered is allowed (prices and
    /// quantities move); the order book and committed-cost reports show the excess.
    /// </summary>
    private async Task ConsumeAsync(Company company, CommitmentKind kind, string source, string number, Guid partyId, string currency, DateOnly date,
        decimal amount, Guid? documentId, Guid? journalId, CancellationToken ct)
    {
        var commitment = await CommitmentAsync(company, kind, source, number, ct);
        if (commitment.PartyId != partyId)
            throw new DomainException("commitment_party", $"{commitment.Label} {commitment.Number} is for another {(kind == CommitmentKind.SalesOrder ? "customer" : "supplier")}.");
        if (commitment.Status == CommitmentStatus.Cancelled)
            throw new DomainException("commitment_closed", $"{commitment.Label} {commitment.Number} was cancelled.");
        if (commitment.CurrencyCode != currency)
            throw new DomainException("currency_mismatch", $"{commitment.Label} {commitment.Number} is in {commitment.CurrencyCode}, not {currency}.");
        if (amount <= 0) return;
        db.CommitmentConsumptions.Add(new CommitmentConsumption(commitment, date, amount, documentId, journalId, clock.GetUtcNow()));
        await db.SaveChangesAsync(ct);
    }

    // ---- Supplier payments

    private async Task<AdapterOutcome> DraftPaymentAsync(Company company, IntegrationEvent e, CancellationToken ct)
    {
        var p = Read<PaymentPayload>(e);
        if (p.Bills is not { Count: > 0 }) throw new DomainException("invalid_payload", "The payment names no bills.");
        var supplier = await PartyAsync(company, e.Source, TradeLedger.Payables, p.SupplierId, ct);
        var bank = await db.BankAccounts.AsNoTracking().Where(b => b.CompanyId == company.Id && b.Code == p.BankAccountCode)
            .Select(b => (Guid?)b.GlAccountId).SingleOrDefaultAsync(ct)
            ?? throw new DomainException("mapping_missing", $"No bank account {p.BankAccountCode}.");

        var allocations = new List<AllocationLineRequest>();
        foreach (var bill in p.Bills)
        {
            if (bill.Amount <= 0) throw new DomainException("invalid_payload", $"Bill {bill.Reference}: the amount must be above zero.");
            var matches = await db.TradeDocuments.AsNoTracking()
                .Where(d => d.CompanyId == company.Id && d.Ledger == TradeLedger.Payables && d.PartyId == supplier.Id && d.Reference == bill.Reference
                    && d.Kind == TradeDocumentKind.Invoice && d.Status != DocumentStatus.Voided)
                .Select(d => new { d.Id, d.Status }).ToListAsync(ct);
            // A bill still awaiting approval fails the event; the inbox retries, so the payment follows once the bill is posted.
            var posted = matches.Where(m => m.Status == DocumentStatus.Posted).ToList();
            if (posted.Count == 0)
                throw new DomainException(matches.Count == 0 ? "mapping_missing" : "bill_not_posted",
                    matches.Count == 0 ? $"No bill {bill.Reference} from {supplier.Name}." : $"Bill {bill.Reference} from {supplier.Name} is not posted yet.");
            if (posted.Count > 1) throw new DomainException("ambiguous_bill", $"{supplier.Name} has more than one posted bill {bill.Reference}.");
            allocations.Add(new AllocationLineRequest(posted[0].Id, bill.Amount));
        }

        var payment = await settlements.CreateAsync(company.Id, TradeLedger.Payables, new SettlementRequest(supplier.Id, p.Date, bank,
            p.Method ?? PaymentMethod.BankTransfer, Reference: p.Reference ?? p.PaymentId, Description: p.Description ?? $"Payment {p.PaymentId} from Procurement",
            Allocations: allocations), ct);
        return new AdapterOutcome("SupplierPayment", payment.Id);
    }

    // ---- Billing from ServiceOps and Projects

    private async Task<AdapterOutcome> DraftBillingAsync(Company company, IntegrationEvent e, CancellationToken ct)
    {
        var p = Read<BillingPayload>(e);
        if (p.Lines is not { Count: > 0 }) throw new DomainException("invalid_payload", "The billing has no lines.");
        if (string.IsNullOrWhiteSpace(p.ProjectCode)) throw new DomainException("invalid_payload", "Name the work order, contract or project (projectCode).");
        var customer = p.CustomerId is { } crmId ? await PartyAsync(company, "crm", TradeLedger.Receivables, crmId, ct)
            : p.CustomerCode is { } code ? await db.Parties.AsNoTracking().SingleOrDefaultAsync(x => x.CompanyId == company.Id
                    && x.Ledger == TradeLedger.Receivables && x.Code == code.ToUpperInvariant(), ct)
                ?? throw new DomainException("mapping_missing", $"No customer {code}.")
            : throw new DomainException("invalid_payload", "Name the customer by customerId (CRM) or customerCode.");

        var revenue = await DefaultAccountAsync(company, e.Source, "revenue", "4200", ct);
        var lines = p.Lines.Select(l => l with { ProjectCode = l.ProjectCode ?? p.ProjectCode }).ToList();
        var requests = await DocumentLinesAsync(company, e.Source, lines, TradeLedger.Receivables, ct, revenue);
        var document = await documents.CreateAsync(company.Id, TradeLedger.Receivables, TradeDocumentKind.Invoice,
            new TradeDocumentRequest(customer.Id, p.Date, requests, p.DueDate, null, p.Reference ?? e.EventId,
                p.Description ?? $"{Describe(e.EventType)} {p.ProjectCode.ToUpperInvariant()}"), ct);
        if (p.QuotationNumber is { } quotation)
            await ConsumeAsync(company, CommitmentKind.SalesOrder, "crm", quotation, customer.Id, document.CurrencyCode, p.Date, document.NetAmount, document.Id, null, ct);
        return new AdapterOutcome("SalesInvoice", document.Id);

        static string Describe(string eventType) => eventType switch
        {
            "workorder.billed" => "Work order",
            "contract.billed" => "Contract",
            _ => "Milestone",
        };
    }

    // ---- Job costs and maintenance

    private async Task<AdapterOutcome> PostCostsAsync(Company company, IntegrationEvent e, bool maintenance, CancellationToken ct)
    {
        var p = Read<CostsPayload>(e);
        if (p.Lines is not { Count: > 0 }) throw new DomainException("invalid_payload", "The payload has no cost lines.");
        if (string.IsNullOrWhiteSpace(p.Reference)) throw new DomainException("invalid_payload", "The payload has no reference.");
        var refs = await RefsAsync(company, ct);
        var assets = new Dictionary<string, FixedAsset>(StringComparer.OrdinalIgnoreCase);
        var specs = new List<JournalLineSpec>();
        var byAsset = new Dictionary<Guid, decimal>();

        for (var i = 0; i < p.Lines.Count; i++)
        {
            var l = p.Lines[i];
            if (l.Amount <= 0) throw new DomainException("invalid_payload", $"Line {i + 1}: the amount must be above zero.");
            var type = l.Type;
            if (maintenance && type == CostType.Other && l.AccountCode is null && l.Account is null) type = CostType.Maintenance;
            var (debitCode, creditCode) = CostDefaults[type];
            var key = $"costs.{type.ToString().ToLowerInvariant()}";

            var debit = l.AccountCode is not null || l.Account is not null ? await LineAccountAsync(company, e.Source, l.AccountCode, l.Account, i, ct)
                : debitCode.Length > 0 ? await DefaultAccountAsync(company, e.Source, key, debitCode, ct)
                : throw new DomainException("invalid_payload", $"Line {i + 1}: a cost of type Other needs accountCode or account.");
            var credit = l.CreditAccountCode is not null ? await LineAccountAsync(company, e.Source, l.CreditAccountCode, null, i, ct)
                : await DefaultAccountAsync(company, e.Source, key + ".credit", creditCode, ct);

            var dims = refs.Dimensions(l.CostCentreCode, l.DepartmentCode, l.ProjectCode ?? p.ProjectCode);
            var branch = refs.Branch(l.BranchCode);
            if ((l.AssetTag ?? p.AssetTag) is { } tag)
            {
                var asset = await AssetAsync(company, tag, assets, ct);
                // Costs land where the asset is, unless the line says otherwise.
                dims = new LineDimensions(dims.CostCentreId ?? asset.CostCentreId, dims.DepartmentId ?? asset.DepartmentId, dims.ProjectId ?? asset.ProjectId);
                branch ??= asset.BranchId;
                byAsset[asset.Id] = byAsset.GetValueOrDefault(asset.Id) + l.Amount;
            }
            else if (maintenance)
                throw new DomainException("invalid_payload", $"Line {i + 1}: name the asset maintained (assetTag on the line or the event).");

            specs.Add(new JournalLineSpec(debit, l.Amount, 0m, company.BaseCurrency, 1m, branch, l.Description, Dimensions: dims));
            // The credit side leaves the job: it keeps cost centre and department but not the project, so moving labour or
            // stock into a project does not cancel itself out in project costing.
            specs.Add(new JournalLineSpec(credit, 0m, l.Amount, company.BaseCurrency, 1m, branch, l.Description,
                Dimensions: dims with { ProjectId = null }));
        }

        var source = e.Source.ToUpperInvariant();
        var description = p.Description ?? (maintenance ? "Maintenance" : "Job costs") + (p.ProjectCode is { } code ? $" {code.ToUpperInvariant()}" : "") + $" ({p.Reference})";
        var journal = await posting.PostDocumentAsync(company, new DocumentPosting(source, e.EventId, $"inbox:{e.Source}:{e.EventId}", p.Date,
            description, p.Reference, specs), ct);

        var now = clock.GetUtcNow();
        foreach (var (assetId, amount) in byAsset)
            db.AssetMaintenance.Add(new AssetMaintenance(company.Id, assetId, journal.Id, p.Date, amount, e.Source, p.Reference, p.ProjectCode, now));
        if (byAsset.Count > 0) await db.SaveChangesAsync(ct);
        return new AdapterOutcome(maintenance ? "Maintenance" : "JobCosts", journal.Id, journal.Id);
    }

    private async Task<FixedAsset> AssetAsync(Company company, string tag, Dictionary<string, FixedAsset> cache, CancellationToken ct)
    {
        if (cache.TryGetValue(tag, out var cached)) return cached;
        var found = await db.FixedAssets.AsNoTracking()
            .Where(a => a.CompanyId == company.Id && (a.TagNumber == tag || a.Number == tag))
            .ToListAsync(ct);
        var asset = found.Count switch
        {
            1 => found[0],
            0 => throw new DomainException("mapping_missing", $"No fixed asset with tag or number {tag}."),
            _ => throw new DomainException("ambiguous_asset", $"More than one fixed asset has tag or number {tag}."),
        };
        if (asset.Status is AssetStatus.Disposed)
            throw new DomainException("asset_disposed", $"Fixed asset {tag} has been disposed of.");
        return cache[tag] = asset;
    }

    // ---- Project budgets

    private async Task<AdapterOutcome> ApproveProjectBudgetAsync(Company company, IntegrationEvent e, CancellationToken ct)
    {
        var p = Read<ProjectBudgetPayload>(e);
        if (p.EstimatedTotalCost < 0 || p.ContractValue < 0) throw new DomainException("invalid_payload", "Budget amounts cannot be negative.");
        var code = (p.Code ?? "").Trim().ToUpperInvariant();
        var project = await db.Dimensions.AsNoTracking().SingleOrDefaultAsync(d => d.CompanyId == company.Id && d.Type == DimensionType.Project && d.Code == code, ct)
            ?? throw new DomainException("mapping_missing", $"No project {code}; send project.upserted first.");
        await dimensions.SetProjectAsync(company.Id, project.Id, new ProjectDetailsRequest(project.CustomerId, project.StartDate, project.EndDate,
            p.ContractValue ?? project.ContractValue, project.ProjectStatus ?? ProjectStatus.Planned, project.ProjectKind ?? ProjectKind.Project,
            p.EstimatedTotalCost), ct);
        return new AdapterOutcome("Project", project.Id);
    }
}
