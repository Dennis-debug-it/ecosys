using Ecosys.Finance.Domain.Common;
using Ecosys.Finance.Domain.Journals;

namespace Ecosys.Finance.Domain.Ledger;

/// <summary>
/// A general ledger account. Header accounts group others and take no postings.
/// Control accounts are fed only by their sub-ledger (AP, AR, banking, assets) through system journals.
/// </summary>
public sealed class Account : ITenantOwned
{
    private Account() { }

    public static Account Create(
        Guid companyId,
        string code,
        string name,
        AccountType type,
        Guid? parentId,
        bool isPostable,
        bool isControlAccount,
        string? currencyCode,
        AccountCategory? category = null)
    {
        if (isControlAccount && !isPostable)
            throw new DomainException("validation", "A control account must be postable.");

        return new Account
        {
            Id = Guid.NewGuid(),
            CompanyId = companyId,
            Code = Guard.Required(code, "Account code", 30),
            Name = Guard.Required(name, "Account name", 200),
            Type = type,
            Category = AccountCategories.Validate(type, category),
            ParentId = parentId,
            IsPostable = isPostable,
            IsControlAccount = isControlAccount,
            CurrencyCode = currencyCode is null ? null : Guard.CurrencyCode(currencyCode),
            IsActive = true,
        };
    }

    public Guid Id { get; private set; }
    public Guid TenantId { get; set; }
    public Guid CompanyId { get; private set; }
    public string Code { get; private set; } = null!;
    public string Name { get; private set; } = null!;
    public AccountType Type { get; private set; }

    /// <summary>Statement line the account rolls up to.</summary>
    public AccountCategory Category { get; private set; }
    public Guid? ParentId { get; private set; }
    public bool IsPostable { get; private set; }
    public bool IsControlAccount { get; private set; }

    /// <summary>When set, lines on this account must be in this currency (for example a USD bank account).</summary>
    public string? CurrencyCode { get; private set; }

    public bool IsActive { get; private set; }

    /// <summary>For expense accounts only: the cost type job and project costing reports it under.</summary>
    public CostType? CostType { get; private set; }

    public void SetCostType(CostType? costType)
    {
        if (costType is not null && Type != AccountType.Expense)
            throw new DomainException("validation", "Only an expense account has a cost type.");
        CostType = costType;
    }

    public void Rename(string name) => Name = Guard.Required(name, "Account name", 200);

    public void SetCategory(AccountCategory? category) => Category = AccountCategories.Validate(Type, category);

    public void SetParent(Guid? parentId)
    {
        if (parentId == Id)
            throw new DomainException("validation", "An account cannot be its own parent.");
        ParentId = parentId;
    }

    public void Deactivate() => IsActive = false;

    public void Activate() => IsActive = true;

    /// <summary>Checks that a journal line of the given type and currency may post to this account.</summary>
    public void EnsureCanPost(JournalType journalType, string lineCurrency)
    {
        if (!IsActive)
            throw new DomainException("account_inactive", $"Account {Code} is inactive.");
        if (!IsPostable)
            throw new DomainException("account_not_postable", $"Account {Code} is a header account and takes no postings.");
        if (IsControlAccount && journalType == JournalType.Manual)
            throw new DomainException("control_account", $"Account {Code} is a control account. Post to it through its sub-ledger, not a manual journal.");
        if (CurrencyCode is not null && CurrencyCode != lineCurrency)
            throw new DomainException("account_currency", $"Account {Code} only accepts {CurrencyCode}, not {lineCurrency}.");
    }
}
