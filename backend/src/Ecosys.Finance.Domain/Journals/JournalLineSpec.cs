namespace Ecosys.Finance.Domain.Journals;

/// <summary>
/// A journal line as requested, with its currency and exchange rate already resolved.
/// A base-only line (BaseOnly) carries Debit or Credit as a base-currency amount and no transaction-currency
/// amount: it revalues an account held in a foreign currency without changing its foreign balance.
/// </summary>
public sealed record JournalLineSpec(
    Guid AccountId,
    decimal Debit,
    decimal Credit,
    string CurrencyCode,
    decimal ExchangeRate,
    Guid? BranchId = null,
    string? Description = null,
    bool BaseOnly = false,
    Ledger.LineDimensions Dimensions = default);

public sealed record JournalBalance(decimal BaseDebit, decimal BaseCredit)
{
    public decimal Difference => BaseDebit - BaseCredit;
    public bool IsBalanced => Difference == 0m;
}
