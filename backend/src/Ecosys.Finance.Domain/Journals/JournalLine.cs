using Ecosys.Finance.Domain.Common;

namespace Ecosys.Finance.Domain.Journals;

/// <summary>
/// One side of a journal. Exactly one of debit and credit is non-zero. Amounts are held in the
/// transaction currency and, converted at the line's rate, in the company's base currency.
/// </summary>
public sealed class JournalLine : ITenantOwned
{
    private JournalLine() { }

    /// <summary>
    /// The journal's company and date, copied onto each line so reports read one company's lines for a date range from an
    /// index, without scanning every tenant's lines. Set by the journal and kept in step with it while it is a draft;
    /// once posted, neither can change.
    /// </summary>
    public Guid CompanyId { get; private set; }

    public DateOnly EntryDate { get; private set; }

    /// <summary>
    /// True once the journal is posted. With <see cref="IsClosing"/> it lets reports total posted lines without joining
    /// every line to its journal. The database checks at commit that it always matches the journal's status.
    /// </summary>
    public bool IsPosted { get; private set; }

    /// <summary>A line of a year-end closing journal, or of a reversal of one. Results for a period leave these out.</summary>
    public bool IsClosing { get; private set; }

    internal void Stamp(Guid companyId, DateOnly entryDate, bool posted, bool closing)
    {
        CompanyId = companyId;
        EntryDate = entryDate;
        IsPosted = posted;
        IsClosing = closing;
    }

    internal static JournalLine From(JournalLineSpec spec, int lineNumber, CurrencyContext currencies)
    {
        if (spec.AccountId == Guid.Empty)
            throw new DomainException("validation", $"Line {lineNumber}: account is required.");

        var currency = Guard.CurrencyCode(spec.CurrencyCode);
        if (spec.BaseOnly) return BaseAdjustment(spec, lineNumber, currency, currencies);
        var decimals = currencies.DecimalsOf(currency);

        if (spec.Debit < 0 || spec.Credit < 0)
            throw new DomainException("validation", $"Line {lineNumber}: amounts cannot be negative. Use the other side instead.");
        if ((spec.Debit == 0) == (spec.Credit == 0))
            throw new DomainException("validation", $"Line {lineNumber}: enter either a debit or a credit, not both or neither.");

        var amount = spec.Debit + spec.Credit;
        if (!Money.HasAtMostDecimals(amount, decimals))
            throw new DomainException("validation", $"Line {lineNumber}: {currency} allows at most {decimals} decimal places.");

        if (spec.ExchangeRate <= 0)
            throw new DomainException("validation", $"Line {lineNumber}: exchange rate must be greater than zero.");
        if (!Money.HasAtMostDecimals(spec.ExchangeRate, Money.RateScale))
            throw new DomainException("validation", $"Line {lineNumber}: exchange rate allows at most {Money.RateScale} decimal places.");
        if (currency == currencies.BaseCurrency && spec.ExchangeRate != 1m)
            throw new DomainException("validation", $"Line {lineNumber}: a base-currency line must have an exchange rate of 1.");

        var baseAmount = Money.Round(amount * spec.ExchangeRate, currencies.BaseDecimals);
        if (baseAmount == 0)
            throw new DomainException("validation", $"Line {lineNumber}: the amount converts to zero in {currencies.BaseCurrency}.");

        return new JournalLine
        {
            Id = Guid.NewGuid(),
            LineNumber = lineNumber,
            AccountId = spec.AccountId,
            BranchId = spec.BranchId,
            CostCentreId = spec.Dimensions.CostCentreId,
            DepartmentId = spec.Dimensions.DepartmentId,
            ProjectId = spec.Dimensions.ProjectId,
            Description = Guard.Optional(spec.Description, "Line description", 500),
            CurrencyCode = currency,
            ExchangeRate = spec.ExchangeRate,
            Debit = spec.Debit,
            Credit = spec.Credit,
            BaseDebit = spec.Debit > 0 ? baseAmount : 0m,
            BaseCredit = spec.Credit > 0 ? baseAmount : 0m,
        };
    }

    private static JournalLine BaseAdjustment(JournalLineSpec spec, int lineNumber, string currency, CurrencyContext currencies)
    {
        if (spec.Debit < 0 || spec.Credit < 0 || (spec.Debit == 0) == (spec.Credit == 0))
            throw new DomainException("validation", $"Line {lineNumber}: enter either a debit or a credit, not both or neither.");
        var amount = spec.Debit + spec.Credit;
        if (!Money.HasAtMostDecimals(amount, currencies.BaseDecimals))
            throw new DomainException("validation", $"Line {lineNumber}: {currencies.BaseCurrency} allows at most {currencies.BaseDecimals} decimal places.");
        return new JournalLine
        {
            Id = Guid.NewGuid(),
            LineNumber = lineNumber,
            AccountId = spec.AccountId,
            BranchId = spec.BranchId,
            CostCentreId = spec.Dimensions.CostCentreId,
            DepartmentId = spec.Dimensions.DepartmentId,
            ProjectId = spec.Dimensions.ProjectId,
            Description = Guard.Optional(spec.Description, "Line description", 500),
            CurrencyCode = currency,
            ExchangeRate = 0m,
            IsBaseOnly = true,
            BaseDebit = spec.Debit,
            BaseCredit = spec.Credit,
        };
    }

    /// <summary>The mirror image of a posted line: same currency, rate and amounts, sides swapped.</summary>
    internal JournalLine Reversed(int lineNumber) => new()
    {
        Id = Guid.NewGuid(),
        LineNumber = lineNumber,
        AccountId = AccountId,
        BranchId = BranchId,
        CostCentreId = CostCentreId,
        DepartmentId = DepartmentId,
        ProjectId = ProjectId,
        Description = Description,
        CurrencyCode = CurrencyCode,
        ExchangeRate = ExchangeRate,
        Debit = Credit,
        Credit = Debit,
        BaseDebit = BaseCredit,
        BaseCredit = BaseDebit,
        IsBaseOnly = IsBaseOnly,
    };

    internal static JournalLine Rounding(int lineNumber, Guid accountId, decimal baseDifference, string baseCurrency) => new()
    {
        Id = Guid.NewGuid(),
        LineNumber = lineNumber,
        AccountId = accountId,
        Description = "Currency conversion rounding",
        CurrencyCode = baseCurrency,
        ExchangeRate = 1m,
        // A positive difference means debits exceed credits, so the rounding line is a credit.
        Debit = baseDifference < 0 ? -baseDifference : 0m,
        Credit = baseDifference > 0 ? baseDifference : 0m,
        BaseDebit = baseDifference < 0 ? -baseDifference : 0m,
        BaseCredit = baseDifference > 0 ? baseDifference : 0m,
    };

    public Guid Id { get; private set; }
    public Guid TenantId { get; set; }
    public Guid JournalEntryId { get; private set; }
    public int LineNumber { get; private set; }
    public Guid AccountId { get; private set; }
    public Guid? BranchId { get; private set; }
    public Guid? CostCentreId { get; private set; }
    public Guid? DepartmentId { get; private set; }
    public Guid? ProjectId { get; private set; }
    public Ledger.LineDimensions Dimensions => new(CostCentreId, DepartmentId, ProjectId);
    public string? Description { get; private set; }
    public string CurrencyCode { get; private set; } = null!;
    public decimal ExchangeRate { get; private set; }
    public decimal Debit { get; private set; }
    public decimal Credit { get; private set; }
    public decimal BaseDebit { get; private set; }
    public decimal BaseCredit { get; private set; }

    /// <summary>A revaluation line: a base-currency amount only, with no transaction-currency amount.</summary>
    public bool IsBaseOnly { get; private set; }
}
