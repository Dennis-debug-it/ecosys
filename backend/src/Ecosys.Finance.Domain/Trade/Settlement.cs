using Ecosys.Finance.Domain.Common;
using Ecosys.Finance.Domain.Journals;
using Ecosys.Finance.Domain.Tax;

namespace Ecosys.Finance.Domain.Trade;

/// <summary>A planned allocation: how much of the settlement goes to which invoice or bill.</summary>
public sealed record SettlementLineSpec(Guid DocumentId, decimal Amount);

/// <summary>Tax withheld from the settlement, with the certificate number when known.</summary>
public sealed record WithholdingSpec(Guid TaxCodeId, decimal Amount, string? CertificateNumber = null);

/// <summary>
/// A customer receipt (receivables) or supplier payment (payables). The total cleared from the party's
/// balance is the cash that moved plus any tax withheld: a customer who withholds 2% VAT pays less cash,
/// and a company that withholds tax pays the supplier less and owes the difference to KRA.
/// </summary>
public sealed class Settlement : ITenantOwned
{
    private readonly List<SettlementWithholding> _withholdings = [];
    private readonly List<SettlementLine> _lines = [];

    private Settlement() { }

    public static Settlement CreateDraft(
        Party party,
        DateOnly date,
        Guid bankAccountId,
        decimal exchangeRate,
        decimal cashAmount,
        PaymentMethod method,
        string? reference,
        string? description,
        string createdBy,
        DateTimeOffset now,
        int decimalPlaces)
    {
        party.EnsureActive();
        if (exchangeRate <= 0)
            throw new DomainException("validation", "Exchange rate must be greater than zero.");
        ValidateAmount(cashAmount, "Cash amount", decimalPlaces, allowZero: true);

        return new Settlement
        {
            Id = Guid.NewGuid(),
            CompanyId = party.CompanyId,
            Ledger = party.Ledger,
            PartyId = party.Id,
            Status = DocumentStatus.Draft,
            Date = date,
            BankAccountId = bankAccountId,
            CurrencyCode = party.CurrencyCode,
            ExchangeRate = exchangeRate,
            CashAmount = cashAmount,
            Method = method,
            Reference = Guard.Optional(reference, "Reference", 100),
            Description = Guard.Optional(description, "Description", 500),
            CreatedBy = Guard.Required(createdBy, "User", 100),
            CreatedAt = now,
        };
    }

    public Guid Id { get; private set; }
    public Guid TenantId { get; set; }
    public Guid CompanyId { get; private set; }
    public TradeLedger Ledger { get; private set; }
    public Guid PartyId { get; private set; }
    public DocumentStatus Status { get; private set; }
    public string? Number { get; private set; }
    public DateOnly Date { get; private set; }

    /// <summary>The bank, cash or M-Pesa general ledger account the money moved through.</summary>
    public Guid BankAccountId { get; private set; }

    public string CurrencyCode { get; private set; } = null!;
    public decimal ExchangeRate { get; private set; }
    public decimal CashAmount { get; private set; }
    public decimal WithholdingAmount { get; private set; }
    public decimal Total => CashAmount + WithholdingAmount;
    public PaymentMethod Method { get; private set; }

    /// <summary>Bank reference, cheque number or M-Pesa transaction code.</summary>
    public string? Reference { get; private set; }

    public string? Description { get; private set; }
    public decimal BaseTotal { get; private set; }
    public decimal AllocatedAmount { get; private set; }
    public decimal AllocatedBase { get; private set; }
    public decimal Unallocated => Status == DocumentStatus.Posted ? Total - AllocatedAmount : 0m;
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
    public DateOnly? VoidDate { get; private set; }
    public string? VoidReason { get; private set; }
    public uint Version { get; private set; }

    public IReadOnlyList<SettlementWithholding> Withholdings => _withholdings;

    /// <summary>Allocations planned before posting; applied when the settlement posts.</summary>
    public IReadOnlyList<SettlementLine> Lines => _lines;

    public void SetWithholding(IReadOnlyList<WithholdingSpec> specs, IReadOnlyDictionary<Guid, TaxCode> taxCodes, int decimalPlaces)
    {
        EnsureDraft();
        if (specs.Select(s => s.TaxCodeId).Distinct().Count() != specs.Count)
            throw new DomainException("validation", "List each withholding tax code once.");

        var items = new List<SettlementWithholding>();
        foreach (var spec in specs.Where(s => s.Amount != 0))
        {
            var tax = taxCodes.TryGetValue(spec.TaxCodeId, out var t) ? t : throw new NotFoundException("Tax code", spec.TaxCodeId);
            if (tax.Kind is not (TaxKind.WithholdingVat or TaxKind.WithholdingIncomeTax))
                throw new DomainException("validation", $"Tax code {tax.Code} is not a withholding tax.");
            ValidateAmount(spec.Amount, $"Withholding {tax.Code}", decimalPlaces, allowZero: false);
            items.Add(new SettlementWithholding(spec.TaxCodeId, spec.Amount, Guard.Optional(spec.CertificateNumber, "Certificate number", 50)));
        }

        _withholdings.Clear();
        _withholdings.AddRange(items);
        WithholdingAmount = items.Sum(i => i.Amount);
    }

    public void SetCashAmount(decimal cashAmount, int decimalPlaces)
    {
        EnsureDraft();
        ValidateAmount(cashAmount, "Cash amount", decimalPlaces, allowZero: true);
        CashAmount = cashAmount;
    }

    public void SetPlannedAllocations(IReadOnlyList<SettlementLineSpec> specs, int decimalPlaces)
    {
        EnsureDraft();
        if (specs.Select(s => s.DocumentId).Distinct().Count() != specs.Count)
            throw new DomainException("validation", "List each document once.");
        foreach (var spec in specs) ValidateAmount(spec.Amount, "Allocation", decimalPlaces, allowZero: false);
        if (specs.Sum(s => s.Amount) > Total)
            throw new DomainException("over_allocation", $"Allocations ({specs.Sum(s => s.Amount)}) exceed the settlement total ({Total}).");

        _lines.Clear();
        _lines.AddRange(specs.Select((s, i) => new SettlementLine(i + 1, s.DocumentId, s.Amount)));
    }

    public void Submit(string userId, DateTimeOffset now)
    {
        EnsureDraft();
        EnsureTotal();
        Status = DocumentStatus.Submitted;
        SubmittedBy = Guard.Required(userId, "User", 100);
        SubmittedAt = now;
    }

    public void ReturnToDraft()
    {
        if (Status != DocumentStatus.Submitted)
            throw new DomainException("not_submitted", "Only a submitted payment can be returned to draft.");
        Status = DocumentStatus.Draft;
        SubmittedBy = null;
        SubmittedAt = null;
    }

    /// <summary>Receipts post from draft; supplier payments need approval by someone other than their creator.</summary>
    public void EnsureCanPost(string userId)
    {
        EnsureTotal();
        if (Status is DocumentStatus.Posted or DocumentStatus.Voided)
            throw new ConflictException("already_posted", $"{Number} is already {Status.ToString().ToLowerInvariant()}.");
        if (Ledger == TradeLedger.Payables)
        {
            if (Status != DocumentStatus.Submitted)
                throw new DomainException("not_submitted", "A supplier payment must be submitted for approval before it is posted.");
            if (string.Equals(userId, CreatedBy, StringComparison.OrdinalIgnoreCase))
                throw new DomainException("segregation_of_duties", "The person who prepared a payment cannot also approve it.");
        }
    }

    public IReadOnlyList<JournalLineSpec> BuildJournal(Guid controlAccountId, IReadOnlyDictionary<Guid, TaxCode> taxCodes)
    {
        var receivable = Ledger == TradeLedger.Receivables;
        var memo = Reference ?? Number;
        JournalLineSpec Line(Guid account, decimal amount, bool debit, string? description) =>
            new(account, debit ? amount : 0m, debit ? 0m : amount, CurrencyCode, ExchangeRate, null, description);

        // Receipt: debit bank and withholding recoverable, credit the customer. Payment: the mirror image.
        var lines = new List<JournalLineSpec> { Line(controlAccountId, Total, !receivable, memo) };
        if (CashAmount > 0) lines.Add(Line(BankAccountId, CashAmount, receivable, memo));
        foreach (var w in _withholdings)
        {
            var tax = taxCodes[w.TaxCodeId];
            var account = (receivable ? tax.SalesAccountId : tax.PurchaseAccountId)
                ?? throw new DomainException("tax_account_missing", $"Withholding code {tax.Code} has no account for this side.");
            lines.Add(Line(account, w.Amount, receivable, $"{tax.Name}{(w.CertificateNumber is null ? "" : $" cert {w.CertificateNumber}")}"));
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

    public void Void(string userId, string reason, DateOnly voidDate, DateTimeOffset now)
    {
        if (voidDate < Date)
            throw new DomainException("validation", "A settlement cannot be voided before its own date.");
        if (Status != DocumentStatus.Posted)
            throw new DomainException("not_posted", "Only a posted settlement can be voided.");
        if (AllocatedAmount != 0)
            throw new DomainException("has_allocations", $"{Number} has allocations. Remove them before voiding.");
        VoidReason = Guard.Required(reason, "Reason", 500);
        VoidedBy = userId;
        VoidedAt = now;
        VoidDate = voidDate;
        Status = DocumentStatus.Voided;
    }

    internal decimal Allocate(decimal amount, int baseDecimals)
    {
        if (Status != DocumentStatus.Posted)
            throw new DomainException("not_posted", "Only a posted settlement can be allocated.");
        if (amount <= 0)
            throw new DomainException("validation", "An allocation must be greater than zero.");
        if (amount > Unallocated)
            throw new DomainException("over_allocation", $"{amount} is more than the {Unallocated} unallocated on {Number}.");

        var baseShare = amount == Unallocated ? BaseTotal - AllocatedBase : Money.Round(amount * ExchangeRate, baseDecimals);
        AllocatedAmount += amount;
        AllocatedBase += baseShare;
        return baseShare;
    }

    internal void Deallocate(decimal amount, decimal baseShare)
    {
        if (amount > AllocatedAmount || baseShare > AllocatedBase)
            throw new InvalidOperationException("Deallocating more than was allocated.");
        AllocatedAmount -= amount;
        AllocatedBase -= baseShare;
    }

    private void EnsureDraft()
    {
        if (Status != DocumentStatus.Draft)
            throw new DomainException("not_draft", $"The settlement is {Status.ToString().ToLowerInvariant()} and can no longer be changed.");
    }

    private void EnsureTotal()
    {
        if (Total <= 0)
            throw new DomainException("validation", "A settlement total must be greater than zero.");
    }

    private static void ValidateAmount(decimal amount, string field, int decimals, bool allowZero)
    {
        if (amount < 0 || !allowZero && amount == 0)
            throw new DomainException("validation", $"{field} must be greater than zero.");
        if (!Money.HasAtMostDecimals(amount, decimals))
            throw new DomainException("validation", $"{field} allows at most {decimals} decimal places.");
    }
}

public sealed class SettlementWithholding : ITenantOwned
{
    private SettlementWithholding() { }

    internal SettlementWithholding(Guid taxCodeId, decimal amount, string? certificateNumber)
    {
        Id = Guid.NewGuid();
        TaxCodeId = taxCodeId;
        Amount = amount;
        CertificateNumber = certificateNumber;
    }

    public Guid Id { get; private set; }
    public Guid TenantId { get; set; }
    public Guid SettlementId { get; private set; }
    public Guid TaxCodeId { get; private set; }
    public decimal Amount { get; private set; }

    /// <summary>The KRA withholding certificate: issued to suppliers, or received from customers.</summary>
    public string? CertificateNumber { get; private set; }

    /// <summary>Records the certificate once it is issued or received. It changes nothing in the ledger.</summary>
    public void RecordCertificate(string certificateNumber) =>
        CertificateNumber = Guard.Required(certificateNumber, "Certificate number", 50);
}

public sealed class SettlementLine : ITenantOwned
{
    private SettlementLine() { }

    internal SettlementLine(int lineNumber, Guid documentId, decimal amount)
    {
        Id = Guid.NewGuid();
        LineNumber = lineNumber;
        DocumentId = documentId;
        Amount = amount;
    }

    public Guid Id { get; private set; }
    public Guid TenantId { get; set; }
    public Guid SettlementId { get; private set; }
    public int LineNumber { get; private set; }
    public Guid DocumentId { get; private set; }
    public decimal Amount { get; private set; }
}
