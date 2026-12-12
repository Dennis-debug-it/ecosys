using Ecosys.Finance.Domain.Common;
using Ecosys.Finance.Domain.Ledger;

namespace Ecosys.Finance.Domain.Banking;

public enum BankAccountKind
{
    Bank,
    Cash,
    PettyCash,
    MobileMoney,
}

/// <summary>
/// A bank, cash, petty cash or mobile money account. Each is backed by one general ledger account of the
/// cash and bank category; the bank account adds the details needed for statements and reconciliation.
/// </summary>
public sealed class BankAccount : ITenantOwned
{
    private BankAccount() { }

    public static BankAccount Create(Guid companyId, string code, string name, BankAccountKind kind, Account glAccount, string baseCurrency,
        string? bankName, string? accountNumber, string? branchCode)
    {
        if (glAccount.CompanyId != companyId)
            throw new DomainException("validation", "The ledger account belongs to another company.");
        if (glAccount.Category != AccountCategory.CashAndBank || !glAccount.IsPostable || glAccount.IsControlAccount || !glAccount.IsActive)
            throw new DomainException("validation", $"Account {glAccount.Code} must be an active, postable cash and bank account.");

        var account = new BankAccount
        {
            Id = Guid.NewGuid(),
            CompanyId = companyId,
            Code = Guard.Required(code, "Code", 30).ToUpperInvariant(),
            Kind = kind,
            GlAccountId = glAccount.Id,
            CurrencyCode = glAccount.CurrencyCode ?? baseCurrency,
            IsActive = true,
        };
        account.Update(name, bankName, accountNumber, branchCode, true);
        return account;
    }

    public Guid Id { get; private set; }
    public Guid TenantId { get; set; }
    public Guid CompanyId { get; private set; }
    public string Code { get; private set; } = null!;
    public string Name { get; private set; } = null!;
    public BankAccountKind Kind { get; private set; }
    public Guid GlAccountId { get; private set; }

    /// <summary>The ledger account's currency, or the base currency when it accepts any.</summary>
    public string CurrencyCode { get; private set; } = null!;

    public string? BankName { get; private set; }
    public string? AccountNumber { get; private set; }
    public string? BranchCode { get; private set; }
    public bool IsActive { get; private set; }

    /// <summary>The statement date of the last completed reconciliation. Matches on or before it are locked.</summary>
    public DateOnly? ReconciledTo { get; private set; }

    public decimal? ReconciledBalance { get; private set; }

    public void Update(string name, string? bankName, string? accountNumber, string? branchCode, bool isActive)
    {
        Name = Guard.Required(name, "Name", 200);
        BankName = Guard.Optional(bankName, "Bank name", 100);
        AccountNumber = Guard.Optional(accountNumber, "Account number", 50);
        BranchCode = Guard.Optional(branchCode, "Branch code", 20);
        IsActive = isActive;
    }

    public void EnsureActive()
    {
        if (!IsActive) throw new DomainException("bank_account_inactive", $"Bank account {Code} is inactive.");
    }

    internal void MarkReconciled(DateOnly statementDate, decimal balance)
    {
        if (ReconciledTo is { } last && statementDate <= last)
            throw new DomainException("validation", $"Bank account {Code} is already reconciled to {last:yyyy-MM-dd}.");
        ReconciledTo = statementDate;
        ReconciledBalance = balance;
    }

    /// <summary>Statement lines dated on or before the last reconciliation cannot be rematched.</summary>
    public void EnsureNotReconciled(DateOnly date)
    {
        if (ReconciledTo is { } last && date <= last)
            throw new DomainException("period_reconciled", $"Bank account {Code} is reconciled to {last:yyyy-MM-dd}; items on or before it are locked.");
    }
}
