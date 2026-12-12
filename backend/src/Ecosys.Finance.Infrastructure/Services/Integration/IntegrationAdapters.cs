using System.Text.Json;
using Ecosys.Finance.Domain.Commitments;
using Ecosys.Finance.Domain.Common;
using Ecosys.Finance.Domain.Dimensions;
using Ecosys.Finance.Domain.Integration;
using Ecosys.Finance.Domain.Journals;
using Ecosys.Finance.Domain.Ledger;
using Ecosys.Finance.Domain.Setup;
using Ecosys.Finance.Domain.Trade;
using Ecosys.Finance.Infrastructure.Persistence;
using Ecosys.Finance.Infrastructure.Services.Planning;
using Ecosys.Finance.Infrastructure.Services.Trade;
using Microsoft.EntityFrameworkCore;

namespace Ecosys.Finance.Infrastructure.Services.Integration;

// ---- Payloads of the typed events. Other Ecosys products send these; anything else falls back to the generic posting payload.

/// <summary>A customer (CRM) or supplier (Procurement), keyed by the sender's id. The code defaults to the id.</summary>
public sealed record PartyPayload(string Id, string Name, string? Code = null, string? TaxPin = null, string? Email = null, string? Phone = null,
    string? Address = null, int? PaymentTermsDays = null, decimal? CreditLimit = null, string? Currency = null, bool? IsActive = null);

/// <summary>
/// A line of an invoice, bill or goods received note. The account is named by code or by a mapped key; a bill line that
/// names a goods received note clears goods received not invoiced instead.
/// </summary>
public sealed record DocumentLinePayload(string Description, decimal Quantity, decimal UnitPrice, string? AccountCode = null, string? Account = null,
    string? TaxCode = null, decimal? DiscountPercent = null, string? GrnNumber = null, string? BranchCode = null, string? CostCentreCode = null,
    string? DepartmentCode = null, string? ProjectCode = null);

/// <summary>
/// A sales invoice (CRM, customer by CRM id) or a supplier bill (Procurement, supplier by Procurement id). It arrives as a draft.
/// An invoice may name the quotation it bills, and a bill the purchase order: the document uses up that commitment.
/// </summary>
public sealed record DocumentPayload(string PartyId, DateOnly Date, List<DocumentLinePayload> Lines, DateOnly? DueDate = null, string? Reference = null,
    string? Description = null, string? QuotationNumber = null, string? PoNumber = null);

/// <summary>Goods or services received before the supplier's bill: debits the lines, credits goods received not invoiced.</summary>
public sealed record GrnPayload(string GrnNumber, string SupplierId, DateOnly Date, List<DocumentLinePayload> Lines, string? Description = null,
    string? PoNumber = null);

/// <summary>A project, contract or work order, keyed by its code. A customer is named by CRM id or customer code.</summary>
public sealed record ProjectPayload(string Code, string Name, ProjectKind? Kind = null, ProjectStatus? Status = null, string? CustomerId = null,
    string? CustomerCode = null, DateOnly? StartDate = null, DateOnly? EndDate = null, decimal? ContractValue = null, decimal? EstimatedTotalCost = null);

/// <summary>Payroll cost of one cost centre, department, project or branch (all optional).</summary>
public sealed record PayrollCostLine(decimal Gross, decimal EmployerContributions = 0m, string? BranchCode = null, string? CostCentreCode = null,
    string? DepartmentCode = null, string? ProjectCode = null);

/// <summary>
/// A payroll run from HRMIS. Statutory amounts include the employer's share where there is one (NSSF, housing levy), so
/// gross plus employer contributions equals PAYE, statutory, other deductions and net pay together.
/// </summary>
public sealed record PayrollPayload(string PayrollId, DateOnly Date, List<PayrollCostLine> Costs, decimal Paye, decimal Nssf, decimal Shif,
    decimal HousingLevy, decimal NetPay, decimal Nita = 0m, decimal OtherDeductions = 0m, string? Period = null);

/// <summary>What an adapter did.</summary>
public sealed record AdapterOutcome(string TargetType, Guid TargetId, Guid? JournalId = null);

/// <summary>
/// Typed adapters for the other Ecosys products. Master data (customers, suppliers, projects) is upserted by the sender's
/// id; invoices and bills arrive as drafts that follow the normal approval, eTIMS and numbering; goods received notes and
/// payroll post journals at once. Default accounts are the Kenya chart's, and each can be remapped per source.
/// </summary>
public sealed partial class IntegrationAdapters(
    FinanceDbContext db,
    PostingEngine posting,
    PartyService parties,
    TradeDocumentService documents,
    DimensionService dimensions,
    SettlementService settlements,
    JournalLineResolver resolver,
    TimeProvider clock)
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web)
    {
        Converters = { new System.Text.Json.Serialization.JsonStringEnumConverter() },
    };

    /// <summary>Source and event type of every typed event, for the inbox screen and the developer documentation.</summary>
    public static readonly IReadOnlyList<(string Source, string EventType, string Effect)> Catalogue =
    [
        ("crm", "customer.upserted", "Creates or updates the customer"),
        ("crm", "invoice.created", "Creates a draft sales invoice"),
        ("procurement", "supplier.upserted", "Creates or updates the supplier"),
        ("procurement", "grn.received", "Posts the receipt: debit the lines, credit goods received not invoiced (2110)"),
        ("procurement", "bill.received", "Creates a draft supplier bill; lines naming a GRN clear 2110"),
        ("projects", "project.upserted", "Creates or updates the project or contract"),
        ("serviceops", "workorder.upserted", "Creates or updates the work order as a project of kind work order"),
        ("cmms", "workorder.upserted", "Creates or updates the work order as a project of kind work order"),
        ("hrmis", "payroll.posted", "Posts the payroll journal by cost centre"),
        ("crm", "quotation.approved", "Records the accepted quotation in the order book; invoices naming it use it up"),
        ("crm", "quotation.cancelled", "Takes the quotation out of the order book"),
        ("procurement", "po.approved", "Records the purchase order as committed spend; goods received and bills naming it use it up"),
        ("procurement", "po.closed", "Releases what is left of the purchase order"),
        ("procurement", "po.cancelled", "Cancels the purchase order"),
        ("procurement", "payment.made", "Creates a draft supplier payment allocated to the bills it pays"),
        ("serviceops", "workorder.billed", "Creates a draft sales invoice for the work order, tagged to it"),
        ("serviceops", "contract.billed", "Creates a draft sales invoice for the contract period, tagged to the contract"),
        ("projects", "milestone.billed", "Creates a draft sales invoice for the milestone, tagged to the project"),
        ("serviceops", "costs.incurred", "Posts job costs (labour, materials, transport, subcontract) to the work order"),
        ("projects", "costs.incurred", "Posts project costs to the project"),
        ("cmms", "costs.incurred", "Posts maintenance costs to the work order"),
        ("cmms", "maintenance.completed", "Posts the maintenance cost and links it to the fixed asset"),
        ("projects", "budget.approved", "Sets the project's approved cost budget and contract value"),
    ];

    public static bool Handles(string source, string eventType) => Catalogue.Any(c => c.Source == source && c.EventType == eventType);

    /// <summary>Applies the event. Call inside the posting transaction, so the record and the event status commit together.</summary>
    public Task<AdapterOutcome> ApplyAsync(Company company, IntegrationEvent e, CancellationToken ct) => (e.Source, e.EventType) switch
    {
        ("crm", "customer.upserted") => UpsertPartyAsync(company, e, TradeLedger.Receivables, ct),
        ("procurement", "supplier.upserted") => UpsertPartyAsync(company, e, TradeLedger.Payables, ct),
        ("crm", "invoice.created") => DraftDocumentAsync(company, e, TradeLedger.Receivables, ct),
        ("procurement", "bill.received") => DraftDocumentAsync(company, e, TradeLedger.Payables, ct),
        ("procurement", "grn.received") => PostGrnAsync(company, e, ct),
        ("projects", "project.upserted") => UpsertProjectAsync(company, e, null, ct),
        ("serviceops" or "cmms", "workorder.upserted") => UpsertProjectAsync(company, e, ProjectKind.WorkOrder, ct),
        ("hrmis", "payroll.posted") => PostPayrollAsync(company, e, ct),
        ("crm", "quotation.approved") => UpsertCommitmentAsync(company, e, CommitmentKind.SalesOrder, ct),
        ("procurement", "po.approved") => UpsertCommitmentAsync(company, e, CommitmentKind.PurchaseOrder, ct),
        ("crm", "quotation.cancelled") => CloseCommitmentAsync(company, e, CommitmentKind.SalesOrder, CommitmentStatus.Cancelled, ct),
        ("procurement", "po.closed") => CloseCommitmentAsync(company, e, CommitmentKind.PurchaseOrder, CommitmentStatus.Closed, ct),
        ("procurement", "po.cancelled") => CloseCommitmentAsync(company, e, CommitmentKind.PurchaseOrder, CommitmentStatus.Cancelled, ct),
        ("procurement", "payment.made") => DraftPaymentAsync(company, e, ct),
        ("serviceops", "workorder.billed" or "contract.billed") or ("projects", "milestone.billed") => DraftBillingAsync(company, e, ct),
        ("serviceops" or "projects" or "cmms", "costs.incurred") => PostCostsAsync(company, e, maintenance: false, ct),
        ("cmms", "maintenance.completed") => PostCostsAsync(company, e, maintenance: true, ct),
        ("projects", "budget.approved") => ApproveProjectBudgetAsync(company, e, ct),
        _ => throw new InvalidOperationException($"No adapter for {e.Source}/{e.EventType}."),
    };

    private static T Read<T>(IntegrationEvent e)
    {
        try
        {
            return JsonSerializer.Deserialize<T>(e.Payload, Json) ?? throw new JsonException("Empty payload.");
        }
        catch (JsonException ex)
        {
            throw new DomainException("invalid_payload", $"The payload is not a valid {e.EventType} event: {ex.Message}");
        }
    }

    // ---- Customers and suppliers

    private async Task<AdapterOutcome> UpsertPartyAsync(Company company, IntegrationEvent e, TradeLedger ledger, CancellationToken ct)
    {
        var p = Read<PartyPayload>(e);
        if (string.IsNullOrWhiteSpace(p.Id)) throw new DomainException("invalid_payload", "The payload has no id.");
        var code = (p.Code ?? p.Id).Trim().ToUpperInvariant();
        var existing = await db.Parties.SingleOrDefaultAsync(x => x.CompanyId == company.Id && x.Ledger == ledger
            && x.ExternalSystem == e.Source && x.ExternalId == p.Id, ct);

        // A record keyed in by hand before the link existed is linked by its code, not duplicated.
        if (existing is null)
        {
            existing = await db.Parties.SingleOrDefaultAsync(x => x.CompanyId == company.Id && x.Ledger == ledger && x.Code == code, ct);
            if (existing is { ExternalSystem: not null })
                throw new ConflictException("duplicate_code", $"{ledger.PartyName()} {code} is already linked to {existing.ExternalSystem}/{existing.ExternalId}.");
            existing?.LinkExternal(e.Source, p.Id);
        }

        if (existing is null)
        {
            var created = await parties.CreateAsync(company.Id, ledger, new CreatePartyRequest(code, p.Name, p.Currency, null, p.PaymentTermsDays, p.TaxPin,
                p.Email, p.Phone, p.Address, p.CreditLimit, ExternalSystem: e.Source, ExternalId: p.Id), ct);
            if (p.IsActive == false) await Update(created);
            return new AdapterOutcome(ledger.PartyName(), created.Id);
        }

        if (p.Currency is { } currency && !string.Equals(currency, existing.CurrencyCode, StringComparison.OrdinalIgnoreCase))
            throw new DomainException("currency_change", $"{ledger.PartyName()} {existing.Code} is kept in {existing.CurrencyCode}; a currency cannot change once set.");
        await Update(existing);
        return new AdapterOutcome(ledger.PartyName(), existing.Id);

        // Fields the sender leaves out keep their current values; control account and withholding stay as finance set them.
        Task<Party> Update(Party x) => parties.UpdateAsync(company.Id, ledger, x.Id, new UpdatePartyRequest(p.Name, x.ControlAccountId,
            p.PaymentTermsDays ?? x.PaymentTermsDays, p.TaxPin ?? x.TaxPin, p.Email ?? x.Email, p.Phone ?? x.Phone, p.Address ?? x.Address,
            p.CreditLimit ?? x.CreditLimit, x.WithholdingVatTaxCodeId, x.WithholdingIncomeTaxCodeId, p.IsActive ?? x.IsActive), ct);
    }

    private async Task<Party> PartyAsync(Company company, string source, TradeLedger ledger, string externalId, CancellationToken ct) =>
        await db.Parties.AsNoTracking().SingleOrDefaultAsync(x => x.CompanyId == company.Id && x.Ledger == ledger
            && x.ExternalSystem == source && x.ExternalId == externalId, ct)
        ?? throw new DomainException("mapping_missing", $"No {ledger.PartyName().ToLowerInvariant()} is linked to {source} id {externalId}; send its upsert event first.");

    // ---- Invoices and bills

    private async Task<AdapterOutcome> DraftDocumentAsync(Company company, IntegrationEvent e, TradeLedger ledger, CancellationToken ct)
    {
        var p = Read<DocumentPayload>(e);
        if (p.Lines is not { Count: > 0 }) throw new DomainException("invalid_payload", "The document has no lines.");
        var party = await PartyAsync(company, e.Source, ledger, p.PartyId, ct);
        var lines = await DocumentLinesAsync(company, e.Source, p.Lines, ledger, ct);
        var document = await documents.CreateAsync(company.Id, ledger, TradeDocumentKind.Invoice,
            new TradeDocumentRequest(party.Id, p.Date, lines, p.DueDate, null, p.Reference ?? e.EventId, p.Description), ct);

        // Bill lines that clear a goods received note were used up when the goods arrived; the rest uses up the order now.
        if (ledger == TradeLedger.Receivables && p.QuotationNumber is { } quotation)
            await ConsumeAsync(company, CommitmentKind.SalesOrder, "crm", quotation, party.Id, document.CurrencyCode, p.Date, document.NetAmount, document.Id, null, ct);
        else if (ledger == TradeLedger.Payables && p.PoNumber is { } po)
        {
            var unreceived = p.Lines.Where(l => l.GrnNumber is null).Sum(LineNet);
            if (unreceived > 0)
                await ConsumeAsync(company, CommitmentKind.PurchaseOrder, e.Source, po, party.Id, document.CurrencyCode, p.Date, unreceived, document.Id, null, ct);
        }
        return new AdapterOutcome(ledger == TradeLedger.Receivables ? "SalesInvoice" : "PurchaseBill", document.Id);
    }

    private async Task<List<TradeLineRequest>> DocumentLinesAsync(Company company, string source, List<DocumentLinePayload> lines, TradeLedger ledger,
        CancellationToken ct, Guid? defaultAccount = null)
    {
        var refs = await RefsAsync(company, ct);
        var taxCodes = lines.Select(l => l.TaxCode?.ToUpperInvariant()).OfType<string>().Distinct().ToList();
        var taxes = await db.TaxCodes.AsNoTracking().Where(t => t.CompanyId == company.Id && taxCodes.Contains(t.Code)).ToDictionaryAsync(t => t.Code, t => t.Id, ct);
        var grni = lines.Any(l => l.GrnNumber is not null) ? await DefaultAccountAsync(company, source, "grni", "2110", ct) : Guid.Empty;
        await EnsureGrnsAsync(company, lines, ct);

        var result = new List<TradeLineRequest>();
        for (var i = 0; i < lines.Count; i++)
        {
            var l = lines[i];
            if (l.GrnNumber is not null && ledger != TradeLedger.Payables)
                throw new DomainException("invalid_payload", $"Line {i + 1}: only a supplier bill can name a goods received note.");
            var account = l.GrnNumber is not null ? grni
                : l is { AccountCode: null, Account: null } && defaultAccount is { } fallback ? fallback
                : await LineAccountAsync(company, source, l.AccountCode, l.Account, i, ct);
            Guid? tax = l.TaxCode is { } t ? taxes.TryGetValue(t.ToUpperInvariant(), out var id) ? id
                : throw new DomainException("mapping_missing", $"Line {i + 1}: no tax code {t}.") : null;
            var dims = refs.Dimensions(l.CostCentreCode, l.DepartmentCode, l.ProjectCode);
            result.Add(new TradeLineRequest(account, l.Description, l.Quantity, l.UnitPrice, l.DiscountPercent, tax, null, refs.Branch(l.BranchCode),
                dims.CostCentreId, dims.DepartmentId, dims.ProjectId));
        }
        return result;
    }

    /// <summary>A bill line may clear a goods received note only once it is posted, and not for more than was received.</summary>
    private async Task EnsureGrnsAsync(Company company, List<DocumentLinePayload> lines, CancellationToken ct)
    {
        foreach (var group in lines.Where(l => l.GrnNumber is not null).GroupBy(l => l.GrnNumber!))
        {
            var journalId = await db.JournalEntries.AsNoTracking()
                .Where(j => j.CompanyId == company.Id && j.SourceSystem == "PROCUREMENT" && j.Reference == group.Key && j.IdempotencyKey!.StartsWith("inbox:procurement:"))
                .Select(j => (Guid?)j.Id).FirstOrDefaultAsync(ct)
                ?? throw new DomainException("grn_not_received", $"Goods received note {group.Key} has not been received; send grn.received first.");
            var received = await db.JournalLines.AsNoTracking().Where(l => l.JournalEntryId == journalId).SumAsync(l => l.BaseDebit, ct);
            var billed = group.Sum(LineNet);
            if (billed > received)
                throw new DomainException("grn_overbilled", $"Goods received note {group.Key} was received at {received:N2}; the bill clears {billed:N2}. Put the price difference on its own line.");
        }
    }

    // ---- Goods received

    private async Task<AdapterOutcome> PostGrnAsync(Company company, IntegrationEvent e, CancellationToken ct)
    {
        var p = Read<GrnPayload>(e);
        if (p.Lines is not { Count: > 0 }) throw new DomainException("invalid_payload", "The goods received note has no lines.");
        if (string.IsNullOrWhiteSpace(p.GrnNumber)) throw new DomainException("invalid_payload", "The goods received note has no number.");
        var supplier = await PartyAsync(company, e.Source, TradeLedger.Payables, p.SupplierId, ct);
        if (await db.JournalEntries.AnyAsync(j => j.CompanyId == company.Id && j.SourceSystem == "PROCUREMENT" && j.Reference == p.GrnNumber
                && j.IdempotencyKey!.StartsWith("inbox:procurement:"), ct))
            throw new ConflictException("duplicate_grn", $"Goods received note {p.GrnNumber} is already posted under another event id.");

        var refs = await RefsAsync(company, ct);
        var grni = await DefaultAccountAsync(company, e.Source, "grni", "2110", ct);
        var specs = new List<JournalLineSpec>();
        for (var i = 0; i < p.Lines.Count; i++)
        {
            var l = p.Lines[i];
            var amount = LineNet(l);
            if (amount <= 0) throw new DomainException("invalid_payload", $"Line {i + 1}: the amount must be above zero.");
            specs.Add(new JournalLineSpec(await LineAccountAsync(company, e.Source, l.AccountCode, l.Account, i, ct), amount, 0m, company.BaseCurrency, 1m,
                refs.Branch(l.BranchCode), l.Description, Dimensions: refs.Dimensions(l.CostCentreCode, l.DepartmentCode, l.ProjectCode)));
        }
        specs.Add(new JournalLineSpec(grni, 0m, specs.Sum(s => s.Debit), company.BaseCurrency, 1m, null, $"GRN {p.GrnNumber} - {supplier.Name}"));

        var journal = await posting.PostDocumentAsync(company, new DocumentPosting("PROCUREMENT", e.EventId, $"inbox:{e.Source}:{e.EventId}", p.Date,
            p.Description ?? $"Goods received {p.GrnNumber} from {supplier.Name}", p.GrnNumber, specs), ct);
        if (p.PoNumber is { } po)
            await ConsumeAsync(company, CommitmentKind.PurchaseOrder, e.Source, po, supplier.Id, company.BaseCurrency, p.Date, specs.Sum(x => x.Debit), null, journal.Id, ct);
        return new AdapterOutcome("GoodsReceived", journal.Id, journal.Id);
    }

    // ---- Projects and work orders

    private async Task<AdapterOutcome> UpsertProjectAsync(Company company, IntegrationEvent e, ProjectKind? forcedKind, CancellationToken ct)
    {
        var p = Read<ProjectPayload>(e);
        if (string.IsNullOrWhiteSpace(p.Code)) throw new DomainException("invalid_payload", "The payload has no code.");
        Guid? customer = null;
        if (p.CustomerId is { } crmId) customer = (await PartyAsync(company, "crm", TradeLedger.Receivables, crmId, ct)).Id;
        else if (p.CustomerCode is { } code)
            customer = await db.Parties.AsNoTracking().Where(x => x.CompanyId == company.Id && x.Ledger == TradeLedger.Receivables && x.Code == code.ToUpperInvariant())
                .Select(x => (Guid?)x.Id).SingleOrDefaultAsync(ct) ?? throw new DomainException("mapping_missing", $"No customer {code}.");

        var upper = p.Code.Trim().ToUpperInvariant();
        var project = await db.Dimensions.SingleOrDefaultAsync(d => d.CompanyId == company.Id && d.Type == DimensionType.Project && d.Code == upper, ct);
        if (project is null)
            project = await dimensions.CreateAsync(company.Id, new DimensionRequest(DimensionType.Project, upper, p.Name), ct);
        else
            await dimensions.UpdateAsync(company.Id, project.Id, new DimensionUpdateRequest(p.Name, project.ParentId, project.ManagerUserId, project.IsActive), ct);

        await dimensions.SetProjectAsync(company.Id, project.Id, new ProjectDetailsRequest(customer ?? project.CustomerId, p.StartDate ?? project.StartDate,
            p.EndDate ?? project.EndDate, p.ContractValue ?? project.ContractValue, p.Status ?? project.ProjectStatus ?? ProjectStatus.Planned,
            forcedKind ?? p.Kind ?? project.ProjectKind ?? ProjectKind.Project, p.EstimatedTotalCost ?? project.EstimatedTotalCost), ct);
        return new AdapterOutcome("Project", project.Id);
    }

    // ---- Payroll

    private async Task<AdapterOutcome> PostPayrollAsync(Company company, IntegrationEvent e, CancellationToken ct)
    {
        var p = Read<PayrollPayload>(e);
        if (p.Costs is not { Count: > 0 }) throw new DomainException("invalid_payload", "The payroll has no cost lines.");
        decimal[] amounts = [p.Paye, p.Nssf, p.Shif, p.HousingLevy, p.Nita, p.OtherDeductions, p.NetPay, .. p.Costs.SelectMany(c => new[] { c.Gross, c.EmployerContributions })];
        if (amounts.Any(a => a < 0)) throw new DomainException("invalid_payload", "Payroll amounts cannot be negative.");
        var cost = p.Costs.Sum(c => c.Gross + c.EmployerContributions);
        var settled = p.Paye + p.Nssf + p.Shif + p.HousingLevy + p.Nita + p.OtherDeductions + p.NetPay;
        if (cost != settled)
            throw new DomainException("payroll_unbalanced", $"Gross pay and employer contributions ({cost:N2}) do not equal deductions and net pay ({settled:N2}).");

        var refs = await RefsAsync(company, ct);
        var salaries = await DefaultAccountAsync(company, e.Source, "payroll.salaries", "6100", ct);
        var employer = await DefaultAccountAsync(company, e.Source, "payroll.employer_contributions", "6110", ct);
        var specs = new List<JournalLineSpec>();
        foreach (var c in p.Costs)
        {
            var dims = refs.Dimensions(c.CostCentreCode, c.DepartmentCode, c.ProjectCode);
            var branch = refs.Branch(c.BranchCode);
            if (c.Gross > 0) specs.Add(new JournalLineSpec(salaries, c.Gross, 0m, company.BaseCurrency, 1m, branch, "Gross pay", Dimensions: dims));
            if (c.EmployerContributions > 0) specs.Add(new JournalLineSpec(employer, c.EmployerContributions, 0m, company.BaseCurrency, 1m, branch, "Employer contributions", Dimensions: dims));
        }

        async Task Credit(string key, string code, decimal amount, string description)
        {
            if (amount > 0) specs.Add(new JournalLineSpec(await DefaultAccountAsync(company, e.Source, key, code, ct), 0m, amount, company.BaseCurrency, 1m, null, description));
        }
        await Credit("payroll.paye", "2230", p.Paye, "PAYE");
        await Credit("payroll.nssf", "2250", p.Nssf, "NSSF");
        await Credit("payroll.shif", "2250", p.Shif, "SHIF");
        await Credit("payroll.housing_levy", "2250", p.HousingLevy, "Affordable housing levy");
        await Credit("payroll.nita", "2250", p.Nita, "NITA");
        await Credit("payroll.other_deductions", "2300", p.OtherDeductions, "Other deductions (loans, SACCO, union)");
        await Credit("payroll.net_pay", "2260", p.NetPay, "Net salaries");

        var label = p.Period ?? p.Date.ToString("MMMM yyyy");
        var journal = await posting.PostDocumentAsync(company, new DocumentPosting("HRMIS", e.EventId, $"inbox:{e.Source}:{e.EventId}", p.Date,
            $"Payroll {label}", p.PayrollId, specs), ct);
        return new AdapterOutcome("Payroll", journal.Id, journal.Id);
    }

    // ---- Lookups

    /// <summary>A line's amount net of discount and tax, rounded to cents.</summary>
    private static decimal LineNet(DocumentLinePayload l) => Math.Round(l.Quantity * l.UnitPrice * (1 - (l.DiscountPercent ?? 0m) / 100m), 2);

    private async Task<Guid> LineAccountAsync(Company company, string source, string? code, string? key, int index, CancellationToken ct)
    {
        if (code is not null)
            return await db.Accounts.AsNoTracking().Where(a => a.CompanyId == company.Id && a.Code == code).Select(a => (Guid?)a.Id).SingleOrDefaultAsync(ct)
                ?? throw new DomainException("mapping_missing", $"Line {index + 1}: no account {code}.");
        if (key is not null)
            return await db.IntegrationAccountMaps.AsNoTracking().Where(m => m.CompanyId == company.Id && m.Source == source && m.Key == key)
                .Select(m => (Guid?)m.AccountId).SingleOrDefaultAsync(ct)
                ?? throw new DomainException("mapping_missing", $"Line {index + 1}: no account is mapped for {source} key '{key}'.");
        throw new DomainException("invalid_payload", $"Line {index + 1}: give accountCode or account.");
    }

    /// <summary>The account mapped for the key, else the chart's default code.</summary>
    private async Task<Guid> DefaultAccountAsync(Company company, string source, string key, string defaultCode, CancellationToken ct) =>
        await db.IntegrationAccountMaps.AsNoTracking().Where(m => m.CompanyId == company.Id && m.Source == source && m.Key == key)
            .Select(m => (Guid?)m.AccountId).SingleOrDefaultAsync(ct)
        ?? await db.Accounts.AsNoTracking().Where(a => a.CompanyId == company.Id && a.Code == defaultCode).Select(a => (Guid?)a.Id).SingleOrDefaultAsync(ct)
        ?? throw new DomainException("mapping_missing", $"Map {source} key '{key}' to an account: the chart has no account {defaultCode}.");

    private async Task<Refs> RefsAsync(Company company, CancellationToken ct) => new(
        await db.Branches.AsNoTracking().Where(b => b.CompanyId == company.Id).ToDictionaryAsync(b => b.Code, b => b.Id, ct),
        await db.Dimensions.AsNoTracking().Where(d => d.CompanyId == company.Id).Select(d => new DimensionRef(d.Id, d.Type, d.Code)).ToListAsync(ct));

    private sealed record DimensionRef(Guid Id, DimensionType Type, string Code);

    private sealed record Refs(Dictionary<string, Guid> Branches, List<DimensionRef> Dims)
    {
        public Guid? Branch(string? code) => code is null ? null
            : Branches.TryGetValue(code, out var id) ? id : throw new DomainException("mapping_missing", $"No branch {code}.");

        public LineDimensions Dimensions(string? costCentre, string? department, string? project) =>
            new(Dim(costCentre, DimensionType.CostCentre), Dim(department, DimensionType.Department), Dim(project, DimensionType.Project));

        private Guid? Dim(string? code, DimensionType type) => code is null ? null
            : Dims.FirstOrDefault(d => d.Type == type && d.Code == code.ToUpperInvariant())?.Id
              ?? throw new DomainException("mapping_missing", $"No {type} with code {code}.");
    }
}
