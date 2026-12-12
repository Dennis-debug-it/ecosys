using Ecosys.Finance.Domain.Common;

namespace Ecosys.Finance.Domain.Ledger;

/// <summary>
/// Where an account appears in the financial statements. Each category belongs to one account type.
/// The lines follow IAS 1 and IFRS for SMEs Sections 4 and 5.
/// </summary>
public enum AccountCategory
{
    // Assets
    CashAndBank,
    Receivables,
    Inventory,
    OtherCurrentAsset,
    PropertyPlantEquipment,
    IntangibleAsset,
    OtherNonCurrentAsset,

    // Liabilities
    Payables,
    TaxLiability,
    OtherCurrentLiability,
    Borrowings,
    OtherNonCurrentLiability,

    // Equity
    ShareCapital,
    RetainedEarnings,
    OtherEquity,

    // Revenue
    Revenue,
    OtherIncome,

    // Expenses
    CostOfSales,
    OperatingExpense,
    FinanceCost,
    IncomeTaxExpense,
}

public static class AccountCategories
{
    public static AccountType TypeOf(this AccountCategory category) => category switch
    {
        AccountCategory.CashAndBank or AccountCategory.Receivables or AccountCategory.Inventory or AccountCategory.OtherCurrentAsset
            or AccountCategory.PropertyPlantEquipment or AccountCategory.IntangibleAsset or AccountCategory.OtherNonCurrentAsset => AccountType.Asset,
        AccountCategory.Payables or AccountCategory.TaxLiability or AccountCategory.OtherCurrentLiability
            or AccountCategory.Borrowings or AccountCategory.OtherNonCurrentLiability => AccountType.Liability,
        AccountCategory.ShareCapital or AccountCategory.RetainedEarnings or AccountCategory.OtherEquity => AccountType.Equity,
        AccountCategory.Revenue or AccountCategory.OtherIncome => AccountType.Revenue,
        _ => AccountType.Expense,
    };

    public static bool IsCurrent(this AccountCategory category) => category is
        AccountCategory.CashAndBank or AccountCategory.Receivables or AccountCategory.Inventory or AccountCategory.OtherCurrentAsset or
        AccountCategory.Payables or AccountCategory.TaxLiability or AccountCategory.OtherCurrentLiability;

    public static AccountCategory DefaultFor(AccountType type) => type switch
    {
        AccountType.Asset => AccountCategory.OtherCurrentAsset,
        AccountType.Liability => AccountCategory.OtherCurrentLiability,
        AccountType.Equity => AccountCategory.OtherEquity,
        AccountType.Revenue => AccountCategory.Revenue,
        _ => AccountCategory.OperatingExpense,
    };

    public static AccountCategory Validate(AccountType type, AccountCategory? category)
    {
        var value = category ?? DefaultFor(type);
        if (value.TypeOf() != type)
            throw new DomainException("validation", $"Category {value} belongs to {value.TypeOf()} accounts, not {type}.");
        return value;
    }
}

/// <summary>
/// What an expense account's cost is made of, for job and project costing: labour, materials, transport and subcontract
/// are direct costs of work; overhead is indirect and is spread by allocation rules.
/// </summary>
public enum CostType
{
    Labour,
    Materials,
    Transport,
    Subcontract,
    Equipment,
    Overhead,
    Other,
}
