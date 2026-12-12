using Ecosys.Finance.Domain.Common;
using Ecosys.Finance.Domain.Journals;
using Ecosys.Finance.Domain.Tax;

namespace Ecosys.Finance.Domain.Banking;

public enum CashDirection
{
    /// <summary>Money out: bank charges, petty cash spending, direct payments.</summary>
    Payment,

    /// <summary>Money in: interest, refunds, other receipts not from a customer invoice.</summary>
    Receipt,
}

public sealed record CashbookLineSpec(Guid AccountId, string Description, decimal Amount, Guid? TaxCodeId = null, Guid? BranchId = null,
    Ledger.LineDimensions Dimensions = default);

/// <summary>
/// A direct bank, cash or petty cash transaction that has no invoice or bill: bank charges, interest,
/// petty cash spending. Line amounts exclude VAT; VAT is added per line from its tax code.
/// </summary>
public sealed class CashbookEntry : ITenantOwned
{
    private readonly List<CashbookLine> _lines = [];

    private CashbookEntry() { }

    public static CashbookEntry Create(BankAccount bank, CashDirection direction, DateOnly date, decimal exchangeRate, string? reference,
        string description, IReadOnlyList<CashbookLineSpec> lines, IReadOnlyDictionary<Guid, TaxCode> taxCodes, int decimals,
        string userId, DateTimeOffset now)
    {
        bank.EnsureActive();
        if (exchangeRate <= 0) throw new DomainException("validation", "Exchange rate must be greater than zero.");
        if (lines.Count is 0 or > 200) throw new DomainException("validation", "An entry needs between 1 and 200 lines.");

        var entry = new CashbookEntry
        {
            Id = Guid.NewGuid(),
            CompanyId = bank.CompanyId,
            BankAccountId = bank.Id,
            Direction = direction,
            Date = date,
            CurrencyCode = bank.CurrencyCode,
            ExchangeRate = exchangeRate,
            Reference = Guard.Optional(reference, "Reference", 100),
            Description = Guard.Required(description, "Description", 500),
            CreatedBy = userId,
            CreatedAt = now,
        };
        var number = 0;
        foreach (var spec in lines)
        {
            number++;
            if (spec.Amount <= 0 || !Money.HasAtMostDecimals(spec.Amount, decimals))
                throw new DomainException("validation", $"Line {number}: amount must be positive with at most {decimals} decimal places.");
            var tax = 0m;
            if (spec.TaxCodeId is { } id)
            {
                var code = taxCodes.TryGetValue(id, out var t) ? t : throw new NotFoundException("Tax code", id);
                code.EnsureUsable(TaxKind.Vat);
                tax = code.Calculate(spec.Amount, date, decimals);
            }
            entry._lines.Add(new CashbookLine(number, spec.AccountId, Guard.Required(spec.Description, $"Line {number} description", 500),
                spec.Amount, spec.TaxCodeId, tax, spec.BranchId, spec.Dimensions));
        }
        entry.Total = entry._lines.Sum(l => l.Amount + l.TaxAmount);
        return entry;
    }

    public Guid Id { get; private set; }
    public Guid TenantId { get; set; }
    public Guid CompanyId { get; private set; }
    public Guid BankAccountId { get; private set; }
    public CashDirection Direction { get; private set; }
    public string? Number { get; private set; }
    public DateOnly Date { get; private set; }
    public string CurrencyCode { get; private set; } = null!;
    public decimal ExchangeRate { get; private set; }
    public string? Reference { get; private set; }
    public string Description { get; private set; } = null!;
    public decimal Total { get; private set; }
    public Guid? JournalId { get; private set; }
    public string CreatedBy { get; private set; } = null!;
    public DateTimeOffset CreatedAt { get; private set; }
    public IReadOnlyList<CashbookLine> Lines => _lines;

    public IReadOnlyList<JournalLineSpec> BuildJournal(BankAccount bank, IReadOnlyDictionary<Guid, TaxCode> taxCodes)
    {
        var receipt = Direction == CashDirection.Receipt;
        JournalLineSpec Line(Guid account, decimal amount, bool debit, Guid? branch, string? memo, Ledger.LineDimensions dimensions = default) =>
            new(account, debit ? amount : 0m, debit ? 0m : amount, CurrencyCode, ExchangeRate, branch, memo, Dimensions: dimensions);

        var lines = new List<JournalLineSpec> { Line(bank.GlAccountId, Total, receipt, null, Reference ?? Description) };
        lines.AddRange(_lines.Select(l => Line(l.AccountId, l.Amount, !receipt, l.BranchId, l.Description, l.Dimensions)));
        foreach (var group in _lines.Where(l => l.TaxAmount != 0).GroupBy(l => l.TaxCodeId!.Value))
        {
            var tax = taxCodes[group.Key];
            var account = (receipt ? tax.SalesAccountId : tax.PurchaseAccountId)
                ?? throw new DomainException("tax_account_missing", $"Tax code {tax.Code} has no account for this side.");
            lines.Add(Line(account, group.Sum(l => l.TaxAmount), !receipt, null, tax.Name));
        }
        return lines;
    }

    public DateOnly? VoidDate { get; private set; }
    public string? VoidReason { get; private set; }
    public string? VoidedBy { get; private set; }
    public bool IsVoided => VoidDate is not null;

    public void MarkPosted(string number, Guid journalId)
    {
        Number = number;
        JournalId = journalId;
    }

    /// <summary>Cancels the entry; the caller posts the reversing journal.</summary>
    public void Void(string userId, string reason, DateOnly date)
    {
        if (JournalId is null) throw new DomainException("not_posted", "Only a posted entry can be voided.");
        if (IsVoided) throw new ConflictException("already_voided", $"{Number} is already voided.");
        if (date < Date) throw new DomainException("validation", "A void cannot be dated before the original.");
        VoidReason = Guard.Required(reason, "Reason", 500);
        VoidedBy = userId;
        VoidDate = date;
    }
}

public sealed class CashbookLine : ITenantOwned
{
    private CashbookLine() { }

    internal CashbookLine(int lineNumber, Guid accountId, string description, decimal amount, Guid? taxCodeId, decimal taxAmount, Guid? branchId,
        Ledger.LineDimensions dimensions)
    {
        CostCentreId = dimensions.CostCentreId;
        DepartmentId = dimensions.DepartmentId;
        ProjectId = dimensions.ProjectId;
        Id = Guid.NewGuid();
        LineNumber = lineNumber;
        AccountId = accountId;
        Description = description;
        Amount = amount;
        TaxCodeId = taxCodeId;
        TaxAmount = taxAmount;
        BranchId = branchId;
    }

    public Guid Id { get; private set; }
    public Guid TenantId { get; set; }
    public Guid EntryId { get; private set; }
    public int LineNumber { get; private set; }
    public Guid AccountId { get; private set; }
    public string Description { get; private set; } = null!;
    public decimal Amount { get; private set; }
    public Guid? TaxCodeId { get; private set; }
    public decimal TaxAmount { get; private set; }
    public Guid? BranchId { get; private set; }
    public Guid? CostCentreId { get; private set; }
    public Guid? DepartmentId { get; private set; }
    public Guid? ProjectId { get; private set; }
    public Ledger.LineDimensions Dimensions => new(CostCentreId, DepartmentId, ProjectId);
}
