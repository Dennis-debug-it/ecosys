using Ecosys.Finance.Domain.Common;
using Ecosys.Finance.Domain.Journals;
using Ecosys.Finance.Domain.Tax;

namespace Ecosys.Finance.Domain.Trade;

/// <summary>A document line as requested.</summary>
public sealed record TradeLineSpec(
    Guid AccountId,
    string Description,
    decimal Quantity,
    decimal UnitPrice,
    decimal DiscountPercent = 0m,
    Guid? TaxCodeId = null,
    Guid? WithholdingTaxCodeId = null,
    Guid? BranchId = null,
    Ledger.LineDimensions Dimensions = default);

/// <summary>
/// Sales invoice or credit note (receivables), supplier bill or credit note (payables).
/// Amounts are in the document currency; the base-currency total is fixed at posting.
/// </summary>
public sealed class TradeDocument : ITenantOwned
{
    public const int MaxLines = 500;

    private readonly List<TradeDocumentLine> _lines = [];

    private TradeDocument() { }

    public static TradeDocument CreateDraft(
        Party party,
        TradeDocumentKind kind,
        DateOnly date,
        DateOnly? dueDate,
        decimal exchangeRate,
        string? reference,
        string? description,
        Guid? originalDocumentId,
        string createdBy,
        DateTimeOffset now)
    {
        party.EnsureActive();
        var due = dueDate ?? (kind.IsCharge() ? party.DueDate(date) : date);
        if (due < date)
            throw new DomainException("validation", "The due date cannot be before the document date.");
        if (exchangeRate <= 0)
            throw new DomainException("validation", "Exchange rate must be greater than zero.");
        if (kind == TradeDocumentKind.Invoice && originalDocumentId is not null)
            throw new DomainException("validation", "Only a credit or debit note refers to an original document.");

        return new TradeDocument
        {
            Id = Guid.NewGuid(),
            CompanyId = party.CompanyId,
            Ledger = party.Ledger,
            Kind = kind,
            PartyId = party.Id,
            Status = DocumentStatus.Draft,
            Date = date,
            DueDate = due,
            CurrencyCode = party.CurrencyCode,
            ExchangeRate = exchangeRate,
            Reference = Guard.Optional(reference, "Reference", 100),
            Description = Guard.Optional(description, "Description", 500),
            OriginalDocumentId = originalDocumentId,
            CreatedBy = Guard.Required(createdBy, "User", 100),
            CreatedAt = now,
        };
    }

    public Guid Id { get; private set; }
    public Guid TenantId { get; set; }
    public Guid CompanyId { get; private set; }
    public TradeLedger Ledger { get; private set; }
    public TradeDocumentKind Kind { get; private set; }
    public Guid PartyId { get; private set; }
    public DocumentStatus Status { get; private set; }

    /// <summary>Gap-free number, assigned at posting.</summary>
    public string? Number { get; private set; }

    public DateOnly Date { get; private set; }
    public DateOnly DueDate { get; private set; }
    public string CurrencyCode { get; private set; } = null!;
    public decimal ExchangeRate { get; private set; }

    /// <summary>Customer order number, or the supplier's own invoice number.</summary>
    public string? Reference { get; private set; }

    public string? Description { get; private set; }

    /// <summary>For a credit note: the invoice or bill it corrects.</summary>
    public Guid? OriginalDocumentId { get; private set; }

    public decimal NetAmount { get; private set; }
    public decimal TaxAmount { get; private set; }
    public decimal Total { get; private set; }

    /// <summary>Total in base currency at the document rate, fixed at posting.</summary>
    public decimal BaseTotal { get; private set; }

    /// <summary>Settled by receipts, payments or credit notes, in document currency.</summary>
    public decimal AllocatedAmount { get; private set; }

    /// <summary>The base-currency share of the total already cleared by allocations.</summary>
    public decimal AllocatedBase { get; private set; }

    /// <summary>The control account the document was posted to, fixed at posting.</summary>
    public Guid? ControlAccountId { get; private set; }

    public Guid? JournalId { get; private set; }
    public string CreatedBy { get; private set; } = null!;
    public DateTimeOffset CreatedAt { get; private set; }
    public string? SubmittedBy { get; private set; }
    public DateTimeOffset? SubmittedAt { get; private set; }
    public string? PostedBy { get; private set; }
    public DateTimeOffset? PostedAt { get; private set; }
    public string? VoidedBy { get; private set; }
    public DateTimeOffset? VoidedAt { get; private set; }

    /// <summary>The date of the reversing journal that voided the document.</summary>
    public DateOnly? VoidDate { get; private set; }

    public string? VoidReason { get; private set; }

    /// <summary>KRA eTIMS state of a sales invoice or credit note. A queued invoice is final only once signed.</summary>
    public EtimsStatus EtimsStatus { get; private set; }

    /// <summary>The eTIMS invoice number (a per-device integer sequence).</summary>
    public long? EtimsInvoiceNumber { get; private set; }

    public string? EtimsReceiptNumber { get; private set; }
    public string? EtimsSignature { get; private set; }

    /// <summary>Set on open items brought over from the previous system: the data migration batch that created it.</summary>
    public Guid? ImportBatchId { get; private set; }

    /// <summary>Optimistic concurrency token (PostgreSQL xmin).</summary>
    public uint Version { get; private set; }

    public IReadOnlyList<TradeDocumentLine> Lines => _lines;

    public decimal Outstanding => Status == DocumentStatus.Posted ? Total - AllocatedAmount : 0m;

    public void UpdateHeader(DateOnly date, DateOnly? dueDate, decimal exchangeRate, string? reference, string? description, int paymentTermsDays)
    {
        EnsureDraft();
        var due = dueDate ?? (Kind.IsCharge() ? date.AddDays(paymentTermsDays) : date);
        if (due < date)
            throw new DomainException("validation", "The due date cannot be before the document date.");
        if (exchangeRate <= 0)
            throw new DomainException("validation", "Exchange rate must be greater than zero.");
        Date = date;
        DueDate = due;
        ExchangeRate = exchangeRate;
        Reference = Guard.Optional(reference, "Reference", 100);
        Description = Guard.Optional(description, "Description", 500);
    }

    /// <summary>Replaces the lines and recalculates net, tax and total. VAT is calculated per line and summed.</summary>
    public void SetLines(IReadOnlyList<TradeLineSpec> specs, IReadOnlyDictionary<Guid, TaxCode> taxCodes, int decimalPlaces)
    {
        EnsureDraft();
        if (specs.Count == 0)
            throw new DomainException("validation", "A document needs at least one line.");
        if (specs.Count > MaxLines)
            throw new DomainException("validation", $"A document can have at most {MaxLines} lines.");

        var lines = specs.Select((spec, i) => TradeDocumentLine.From(spec, i + 1, Date, taxCodes, decimalPlaces)).ToList();
        _lines.Clear();
        _lines.AddRange(lines);
        NetAmount = lines.Sum(l => l.NetAmount);
        TaxAmount = lines.Sum(l => l.TaxAmount);
        Total = NetAmount + TaxAmount;
        if (Total <= 0)
            throw new DomainException("validation", "A document total must be greater than zero.");
    }

    public void Submit(string userId, DateTimeOffset now)
    {
        EnsureDraft();
        EnsureHasLines();
        Status = DocumentStatus.Submitted;
        SubmittedBy = Guard.Required(userId, "User", 100);
        SubmittedAt = now;
    }

    public void ReturnToDraft()
    {
        if (Status != DocumentStatus.Submitted)
            throw new DomainException("not_submitted", "Only a submitted document can be returned to draft.");
        Status = DocumentStatus.Draft;
        SubmittedBy = null;
        SubmittedAt = null;
    }

    /// <summary>
    /// Ready to post: receivables documents post from draft; payables documents need approval by someone
    /// other than their creator.
    /// </summary>
    public void EnsureCanPost(string userId)
    {
        EnsureHasLines();
        if (Status is DocumentStatus.Posted or DocumentStatus.Voided)
            throw new ConflictException("already_posted", $"Document {Number} is already {Status.ToString().ToLowerInvariant()}.");
        if (Ledger == TradeLedger.Payables)
        {
            if (Status != DocumentStatus.Submitted)
                throw new DomainException("not_submitted", "A supplier document must be submitted for approval before it is posted.");
            if (string.Equals(userId, CreatedBy, StringComparison.OrdinalIgnoreCase))
                throw new DomainException("segregation_of_duties", "The person who entered a supplier document cannot also approve it.");
        }
    }

    /// <summary>
    /// The posting: control account against line accounts and tax accounts, in document currency at the
    /// document rate. Sales invoices and supplier credit notes debit the control account; the others credit it.
    /// </summary>
    public IReadOnlyList<JournalLineSpec> BuildJournal(Guid controlAccountId, IReadOnlyDictionary<Guid, TaxCode> taxCodes)
    {
        EnsureHasLines();
        var controlDebit = Ledger.DebitsControl(Kind);
        var memo = Number ?? Reference;
        JournalLineSpec Line(Guid account, decimal amount, bool debit, Guid? branch, string? description, Ledger.LineDimensions dimensions = default) =>
            new(account, debit ? amount : 0m, debit ? 0m : amount, CurrencyCode, ExchangeRate, branch, description, Dimensions: dimensions);

        var lines = new List<JournalLineSpec> { Line(controlAccountId, Total, controlDebit, null, memo) };
        lines.AddRange(_lines.Select(l => Line(l.AccountId, l.NetAmount, !controlDebit, l.BranchId, l.Description, l.Dimensions)));

        foreach (var group in _lines.Where(l => l.TaxAmount != 0).GroupBy(l => l.TaxCodeId!.Value))
        {
            var tax = taxCodes[group.Key];
            var account = (Ledger == TradeLedger.Receivables ? tax.SalesAccountId : tax.PurchaseAccountId)
                ?? throw new DomainException("tax_account_missing", $"Tax code {tax.Code} has no {(Ledger == TradeLedger.Receivables ? "sales" : "purchase")} account.");
            lines.Add(Line(account, group.Sum(l => l.TaxAmount), !controlDebit, null, tax.Name));
        }

        return lines;
    }

    public void MarkPosted(string number, Guid journalId, Guid controlAccountId, string userId, DateTimeOffset now, int baseDecimals)
    {
        ControlAccountId = controlAccountId;
        Number = Guard.Required(number, "Number", 40);
        JournalId = journalId;
        BaseTotal = Money.Round(Total * ExchangeRate, baseDecimals);
        Status = DocumentStatus.Posted;
        PostedBy = Guard.Required(userId, "User", 100);
        PostedAt = now;
    }

    /// <summary>
    /// Posts an open item migrated from the previous system under its original number. It was issued (and
    /// for sales, sent to eTIMS) by that system, so it skips approval and is not queued for eTIMS again.
    /// </summary>
    public void MarkMigrated(Guid importBatchId, string legacyNumber, Guid journalId, Guid controlAccountId, string userId,
        DateTimeOffset now, int baseDecimals)
    {
        EnsureDraft();
        EnsureHasLines();
        ImportBatchId = importBatchId;
        MarkPosted(legacyNumber, journalId, controlAccountId, userId, now, baseDecimals);
    }

    public void QueueForEtims(long etimsInvoiceNumber)
    {
        if (Ledger != TradeLedger.Receivables || Status != DocumentStatus.Posted)
            throw new DomainException("validation", "Only posted sales documents go to eTIMS.");
        EtimsStatus = EtimsStatus.Pending;
        EtimsInvoiceNumber = etimsInvoiceNumber;
    }

    public void SetEtimsResult(EtimsStatus status, string? receiptNumber = null, string? signature = null)
    {
        EtimsStatus = status;
        EtimsReceiptNumber = receiptNumber;
        EtimsSignature = signature;
    }

    public void Void(string userId, string reason, DateOnly voidDate, DateTimeOffset now)
    {
        if (EtimsStatus is EtimsStatus.Signed or EtimsStatus.Rejected)
            throw new DomainException("etims_sent", $"Document {Number} has been sent to eTIMS. Issue a credit note instead of voiding it.");
        if (voidDate < Date)
            throw new DomainException("validation", "A document cannot be voided before its own date.");
        if (Status != DocumentStatus.Posted)
            throw new DomainException("not_posted", "Only a posted document can be voided. Delete a draft instead.");
        if (AllocatedAmount != 0)
            throw new DomainException("has_allocations", $"Document {Number} has allocations. Remove them before voiding.");
        VoidReason = Guard.Required(reason, "Reason", 500);
        VoidedBy = userId;
        VoidedAt = now;
        VoidDate = voidDate;
        Status = DocumentStatus.Voided;
    }

    /// <summary>
    /// Records part of the total as settled. The base share is proportional, except that the allocation which
    /// settles the document in full takes whatever base amount is left, so the control account clears exactly.
    /// </summary>
    internal decimal Allocate(decimal amount, int baseDecimals)
    {
        if (Status != DocumentStatus.Posted)
            throw new DomainException("not_posted", $"Document {Number ?? Id.ToString()} is not posted.");
        if (amount <= 0)
            throw new DomainException("validation", "An allocation must be greater than zero.");
        if (amount > Outstanding)
            throw new DomainException("over_allocation", $"{amount} is more than the {Outstanding} outstanding on {Number}.");

        var baseShare = amount == Outstanding ? BaseTotal - AllocatedBase : Money.Round(amount * ExchangeRate, baseDecimals);
        AllocatedAmount += amount;
        AllocatedBase += baseShare;
        return baseShare;
    }

    /// <summary>Undoes an allocation that is being reversed.</summary>
    internal void Deallocate(decimal amount, decimal baseShare)
    {
        if (amount > AllocatedAmount || baseShare > AllocatedBase)
            throw new InvalidOperationException("Deallocating more than was allocated.");
        AllocatedAmount -= amount;
        AllocatedBase -= baseShare;
    }

    /// <summary>Net amount of standard-rated lines: the base for withholding VAT.</summary>
    public decimal StandardRatedNet(IReadOnlyDictionary<Guid, TaxCode> taxCodes) =>
        _lines.Where(l => l.TaxCodeId is { } id && taxCodes.TryGetValue(id, out var t) && t.VatTreatment == VatTreatment.Standard)
              .Sum(l => l.NetAmount);

    private void EnsureDraft()
    {
        if (Status != DocumentStatus.Draft)
            throw new DomainException("not_draft", $"The document is {Status.ToString().ToLowerInvariant()} and can no longer be changed.");
    }

    private void EnsureHasLines()
    {
        if (_lines.Count == 0)
            throw new DomainException("validation", "A document needs at least one line.");
    }
}

public sealed class TradeDocumentLine : ITenantOwned
{
    private TradeDocumentLine() { }

    internal static TradeDocumentLine From(TradeLineSpec spec, int lineNumber, DateOnly date, IReadOnlyDictionary<Guid, TaxCode> taxCodes, int decimals)
    {
        if (spec.AccountId == Guid.Empty)
            throw new DomainException("validation", $"Line {lineNumber}: account is required.");
        if (spec.Quantity <= 0)
            throw new DomainException("validation", $"Line {lineNumber}: quantity must be greater than zero.");
        if (spec.UnitPrice < 0)
            throw new DomainException("validation", $"Line {lineNumber}: unit price cannot be negative.");
        if (spec.DiscountPercent is < 0 or > 100)
            throw new DomainException("validation", $"Line {lineNumber}: discount must be between 0 and 100 percent.");
        if (!Money.HasAtMostDecimals(spec.Quantity, 4) || !Money.HasAtMostDecimals(spec.UnitPrice, 4))
            throw new DomainException("validation", $"Line {lineNumber}: quantity and unit price allow at most 4 decimal places.");

        var net = Money.Round(spec.Quantity * spec.UnitPrice * (1m - spec.DiscountPercent / 100m), decimals);
        var tax = 0m;
        if (spec.TaxCodeId is { } taxId)
        {
            var code = taxCodes.TryGetValue(taxId, out var t) ? t : throw new NotFoundException("Tax code", taxId);
            code.EnsureUsable(TaxKind.Vat);
            tax = code.Calculate(net, date, decimals);
        }
        if (spec.WithholdingTaxCodeId is { } whtId)
        {
            var code = taxCodes.TryGetValue(whtId, out var t) ? t : throw new NotFoundException("Tax code", whtId);
            code.EnsureUsable(TaxKind.WithholdingIncomeTax);
        }

        return new TradeDocumentLine
        {
            Id = Guid.NewGuid(),
            LineNumber = lineNumber,
            AccountId = spec.AccountId,
            Description = Guard.Required(spec.Description, $"Line {lineNumber} description", 500),
            Quantity = spec.Quantity,
            UnitPrice = spec.UnitPrice,
            DiscountPercent = spec.DiscountPercent,
            TaxCodeId = spec.TaxCodeId,
            WithholdingTaxCodeId = spec.WithholdingTaxCodeId,
            BranchId = spec.BranchId,
            CostCentreId = spec.Dimensions.CostCentreId,
            DepartmentId = spec.Dimensions.DepartmentId,
            ProjectId = spec.Dimensions.ProjectId,
            NetAmount = net,
            TaxAmount = tax,
        };
    }

    public Guid Id { get; private set; }
    public Guid TenantId { get; set; }
    public Guid DocumentId { get; private set; }
    public int LineNumber { get; private set; }
    public Guid AccountId { get; private set; }
    public string Description { get; private set; } = null!;
    public decimal Quantity { get; private set; }
    public decimal UnitPrice { get; private set; }
    public decimal DiscountPercent { get; private set; }
    public Guid? TaxCodeId { get; private set; }

    /// <summary>Withholding income tax deducted when this line is paid, such as 5% on professional fees.</summary>
    public Guid? WithholdingTaxCodeId { get; private set; }

    public Guid? BranchId { get; private set; }
    public Guid? CostCentreId { get; private set; }
    public Guid? DepartmentId { get; private set; }
    public Guid? ProjectId { get; private set; }
    public Ledger.LineDimensions Dimensions => new(CostCentreId, DepartmentId, ProjectId);
    public decimal NetAmount { get; private set; }
    public decimal TaxAmount { get; private set; }
    public decimal LineTotal => NetAmount + TaxAmount;
}
