using Ecosys.Finance.Domain.Ledger;

namespace Ecosys.Finance.Infrastructure.Services;

/// <summary>Template "kenya-sme" seeds a chart of accounts, tax codes and default accounts.</summary>
public sealed record CreateCompanyRequest(string Code, string Name, string BaseCurrency, string? TaxPin, string? Template = null);

public sealed record CompanySettingsRequest(
    Guid? ReceivablesAccountId,
    Guid? PayablesAccountId,
    Guid? RetainedEarningsAccountId,
    Guid? ExchangeGainLossAccountId,
    Guid? SuspenseAccountId,
    Guid? RoundingAccountId,
    bool IsWithholdingVatAgent,
    Guid? WithholdingVatTaxCodeId);

public sealed record UpdateCompanyRequest(string Name, string? TaxPin, Guid? RoundingAccountId);

public sealed record CreateBranchRequest(string Code, string Name);

public sealed record UpdateBranchRequest(string Name, bool IsActive);

public sealed record CreateExchangeRateRequest(string FromCurrency, DateOnly RateDate, decimal Rate, string? Source);

public sealed record CreateAccountRequest(
    string Code,
    string Name,
    AccountType Type,
    Guid? ParentId,
    bool IsPostable = true,
    bool IsControlAccount = false,
    string? CurrencyCode = null,
    AccountCategory? Category = null,
    CostType? CostType = null);

public sealed record UpdateAccountRequest(string Name, Guid? ParentId, bool IsActive, AccountCategory? Category = null, CostType? CostType = null);

public sealed record CreateFiscalYearRequest(string Name, DateOnly StartDate, DateOnly EndDate);

public sealed record PeriodStatusRequest(string? Reason);

/// <summary>A journal line as sent by a client. Currency defaults to the base currency; a missing rate is looked up.</summary>
public sealed record JournalLineRequest(
    Guid AccountId,
    decimal Debit,
    decimal Credit,
    string? CurrencyCode = null,
    decimal? ExchangeRate = null,
    Guid? BranchId = null,
    string? Description = null,
    Guid? CostCentreId = null,
    Guid? DepartmentId = null,
    Guid? ProjectId = null)
{
    public Domain.Ledger.LineDimensions Dimensions => new(CostCentreId, DepartmentId, ProjectId);
}

/// <summary>AutoReverseOn: for an accrual or prepayment, the date its reversal posts (normally the first day of the next period).</summary>
public sealed record JournalDraftRequest(
    DateOnly EntryDate,
    string Description,
    string? Reference,
    IReadOnlyList<JournalLineRequest> Lines,
    DateOnly? AutoReverseOn = null);

/// <summary>
/// A journal from a sub-ledger or another Ecosys product. Posted at once, without maker-checker.
/// Sending the same idempotency key again returns the original journal and posts nothing.
/// </summary>
public sealed record SystemPostingRequest(
    string IdempotencyKey,
    string SourceSystem,
    string SourceReference,
    DateOnly EntryDate,
    string Description,
    string? Reference,
    IReadOnlyList<JournalLineRequest> Lines);

public sealed record ReverseJournalRequest(DateOnly ReversalDate, string Reason);
