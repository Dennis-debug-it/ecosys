namespace Ecosys.Finance.Domain.Ledger;

public enum AccountType
{
    Asset,
    Liability,
    Equity,
    Revenue,
    Expense,
}

public static class AccountTypeExtensions
{
    /// <summary>Assets and expenses normally carry debit balances; the rest carry credit balances.</summary>
    public static bool IsDebitNormal(this AccountType type) => type is AccountType.Asset or AccountType.Expense;

    /// <summary>Balance sheet accounts carry forward across years; revenue and expense accounts close to equity.</summary>
    public static bool IsBalanceSheet(this AccountType type) => type is AccountType.Asset or AccountType.Liability or AccountType.Equity;
}
