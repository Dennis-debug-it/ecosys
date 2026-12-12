using Ecosys.Finance.Domain.Common;

namespace Ecosys.Finance.Domain.Trade;

/// <summary>
/// A customer (receivables) or supplier (payables). When another Ecosys product is the system of record
/// (CRM for customers, Procurement for suppliers), <see cref="ExternalSystem"/> and <see cref="ExternalId"/>
/// link the records; Finance still owns the financial attributes below.
/// </summary>
public sealed class Party : ITenantOwned
{
    private Party() { }

    public static Party Create(Guid companyId, TradeLedger ledger, string code, string name, string currencyCode, Guid controlAccountId, int paymentTermsDays) => new()
    {
        Id = Guid.NewGuid(),
        CompanyId = companyId,
        Ledger = ledger,
        Code = Guard.Required(code, "Code", 30).ToUpperInvariant(),
        Name = Guard.Required(name, "Name", 200),
        CurrencyCode = Guard.CurrencyCode(currencyCode),
        ControlAccountId = controlAccountId,
        PaymentTermsDays = ValidTerms(paymentTermsDays),
        IsActive = true,
    };

    public Guid Id { get; private set; }
    public Guid TenantId { get; set; }
    public Guid CompanyId { get; private set; }
    public TradeLedger Ledger { get; private set; }
    public string Code { get; private set; } = null!;
    public string Name { get; private set; } = null!;
    public string? TaxPin { get; private set; }
    public string? Email { get; private set; }
    public string? Phone { get; private set; }
    public string? Address { get; private set; }

    /// <summary>Documents and settlements with this party are in this currency.</summary>
    public string CurrencyCode { get; private set; } = null!;

    public Guid ControlAccountId { get; private set; }
    public int PaymentTermsDays { get; private set; }

    /// <summary>Customers only: the most they may owe, in base currency. Null means no limit.</summary>
    public decimal? CreditLimit { get; private set; }

    /// <summary>
    /// Customers: the customer is a withholding VAT agent and withholds VAT from payments to us.
    /// Suppliers: we withhold VAT when paying them (only when the company is an appointed agent).
    /// </summary>
    public Guid? WithholdingVatTaxCodeId { get; private set; }

    /// <summary>Default withholding income tax for this party's documents, such as 5% on professional fees.</summary>
    public Guid? WithholdingIncomeTaxCodeId { get; private set; }

    /// <summary>Suppliers only. Changed only through a maker-checker request, to stop payment fraud.</summary>
    public string? BankName { get; private set; }
    public string? BankAccountName { get; private set; }
    public string? BankAccountNumber { get; private set; }
    public string? BankBranchCode { get; private set; }

    public string? ExternalSystem { get; private set; }
    public string? ExternalId { get; private set; }
    public bool IsActive { get; private set; }

    /// <summary>When the party's identifying details were erased at the end of the retention period (Data Protection Act 2019).</summary>
    public DateTimeOffset? AnonymisedAt { get; private set; }

    /// <summary>Erases email, phone and address. Allowed at any time: they are not needed for the tax record.</summary>
    public void ClearContactDetails()
    {
        Email = null;
        Phone = null;
        Address = null;
    }

    /// <summary>
    /// Erases everything that identifies the party, once its records are past the retention period. The party keeps its id, so
    /// the ledger, documents and totals stay intact, but it can no longer be traced to a person or business.
    /// </summary>
    public void Anonymise(DateTimeOffset now)
    {
        if (AnonymisedAt is not null)
            throw new DomainException("already_anonymised", "This party has already been anonymised.");
        ClearContactDetails();
        Code = $"ANON-{Id.ToString("N")[..8].ToUpperInvariant()}";
        Name = $"Anonymised {Ledger.PartyName().ToLowerInvariant()}";
        TaxPin = null;
        BankName = BankAccountName = BankAccountNumber = BankBranchCode = null;
        ExternalSystem = ExternalId = null;
        IsActive = false;
        AnonymisedAt = now;
    }

    public void Update(string name, string? taxPin, string? email, string? phone, string? address, int paymentTermsDays,
        Guid controlAccountId, decimal? creditLimit, Guid? withholdingVatTaxCodeId, Guid? withholdingIncomeTaxCodeId, bool isActive)
    {
        if (creditLimit is < 0)
            throw new DomainException("validation", "A credit limit cannot be negative.");
        if (Ledger == TradeLedger.Payables && creditLimit is not null)
            throw new DomainException("validation", "Credit limits apply to customers only.");

        if (AnonymisedAt is not null)
            throw new DomainException("anonymised", "This party has been anonymised and cannot be changed.");
        Name = Guard.Required(name, "Name", 200);
        TaxPin = Guard.Optional(taxPin, "Tax PIN", 20)?.ToUpperInvariant();
        Email = Guard.Optional(email, "Email", 200);
        Phone = Guard.Optional(phone, "Phone", 30);
        Address = Guard.Optional(address, "Address", 500);
        PaymentTermsDays = ValidTerms(paymentTermsDays);
        ControlAccountId = controlAccountId;
        CreditLimit = creditLimit;
        WithholdingVatTaxCodeId = withholdingVatTaxCodeId;
        WithholdingIncomeTaxCodeId = withholdingIncomeTaxCodeId;
        IsActive = isActive;
    }

    public void LinkExternal(string? system, string? id)
    {
        ExternalSystem = Guard.Optional(system, "External system", 50);
        ExternalId = Guard.Optional(id, "External id", 100);
        if ((ExternalSystem is null) != (ExternalId is null))
            throw new DomainException("validation", "Give both the external system and the external id, or neither.");
    }

    /// <summary>Applied only from an approved bank detail change request.</summary>
    internal void SetBankDetails(string? bankName, string? accountName, string? accountNumber, string? branchCode)
    {
        BankName = Guard.Optional(bankName, "Bank name", 100);
        BankAccountName = Guard.Optional(accountName, "Account name", 200);
        BankAccountNumber = Guard.Optional(accountNumber, "Account number", 50);
        BankBranchCode = Guard.Optional(branchCode, "Branch code", 20);
    }

    public DateOnly DueDate(DateOnly documentDate) => documentDate.AddDays(PaymentTermsDays);

    public void EnsureActive()
    {
        if (!IsActive)
            throw new DomainException("party_inactive", $"{Ledger.PartyName()} {Code} is inactive.");
    }

    private static int ValidTerms(int days) =>
        days is >= 0 and <= 365 ? days : throw new DomainException("validation", "Payment terms must be between 0 and 365 days.");
}

/// <summary>
/// A requested change to a supplier's bank details. It takes effect only when a different user approves it,
/// because altered bank details are the most common route to payment fraud.
/// </summary>
public sealed class BankDetailChange : ITenantOwned
{
    private BankDetailChange() { }

    public static BankDetailChange Request(Party supplier, string? bankName, string? accountName, string? accountNumber, string? branchCode, string userId, DateTimeOffset now)
    {
        if (supplier.Ledger != TradeLedger.Payables)
            throw new DomainException("validation", "Bank details are kept for suppliers only.");
        return new BankDetailChange
        {
            Id = Guid.NewGuid(),
            CompanyId = supplier.CompanyId,
            PartyId = supplier.Id,
            BankName = Guard.Optional(bankName, "Bank name", 100),
            BankAccountName = Guard.Optional(accountName, "Account name", 200),
            BankAccountNumber = Guard.Optional(accountNumber, "Account number", 50),
            BankBranchCode = Guard.Optional(branchCode, "Branch code", 20),
            RequestedBy = userId,
            RequestedAt = now,
        };
    }

    public Guid Id { get; private set; }
    public Guid TenantId { get; set; }
    public Guid CompanyId { get; private set; }
    public Guid PartyId { get; private set; }
    public string? BankName { get; private set; }
    public string? BankAccountName { get; private set; }
    public string? BankAccountNumber { get; private set; }
    public string? BankBranchCode { get; private set; }
    public string RequestedBy { get; private set; } = null!;
    public DateTimeOffset RequestedAt { get; private set; }
    public string? ApprovedBy { get; private set; }
    public DateTimeOffset? ApprovedAt { get; private set; }

    /// <summary>Erases the requested bank details when the supplier is anonymised.</summary>
    public void Redact() => BankName = BankAccountName = BankAccountNumber = BankBranchCode = null;

    public void Approve(Party supplier, string userId, DateTimeOffset now)
    {
        if (ApprovedBy is not null)
            throw new DomainException("already_approved", "This change has already been approved.");
        if (string.Equals(userId, RequestedBy, StringComparison.OrdinalIgnoreCase))
            throw new DomainException("segregation_of_duties", "The person who requested a bank detail change cannot approve it.");
        supplier.SetBankDetails(BankName, BankAccountName, BankAccountNumber, BankBranchCode);
        ApprovedBy = userId;
        ApprovedAt = now;
    }
}
