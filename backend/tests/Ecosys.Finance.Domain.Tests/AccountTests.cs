using Ecosys.Finance.Domain.Common;
using Ecosys.Finance.Domain.Journals;
using Ecosys.Finance.Domain.Ledger;
using static Ecosys.Finance.Domain.Tests.TestData;

namespace Ecosys.Finance.Domain.Tests;

public class AccountTests
{
    [Fact]
    public void Control_account_refuses_manual_journals_but_accepts_system_journals()
    {
        var receivables = Account.Create(CompanyId, "1200", "Trade receivables", AccountType.Asset, null, true, true, null);

        Assert.Equal("control_account", Assert.ThrowsAny<DomainException>(() => receivables.EnsureCanPost(JournalType.Manual, "KES")).Code);
        receivables.EnsureCanPost(JournalType.System, "KES");
        receivables.EnsureCanPost(JournalType.Reversal, "KES");
    }

    [Fact]
    public void Header_and_inactive_accounts_take_no_postings()
    {
        var header = Account.Create(CompanyId, "1000", "Current assets", AccountType.Asset, null, false, false, null);
        Assert.Equal("account_not_postable", Assert.ThrowsAny<DomainException>(() => header.EnsureCanPost(JournalType.Manual, "KES")).Code);

        var cash = Account.Create(CompanyId, "1010", "Cash", AccountType.Asset, null, true, false, null);
        cash.Deactivate();
        Assert.Equal("account_inactive", Assert.ThrowsAny<DomainException>(() => cash.EnsureCanPost(JournalType.Manual, "KES")).Code);
    }

    [Fact]
    public void Currency_restricted_account_refuses_other_currencies()
    {
        var usdBank = Account.Create(CompanyId, "1110", "Bank USD", AccountType.Asset, null, true, false, "usd");

        Assert.Equal("USD", usdBank.CurrencyCode);
        usdBank.EnsureCanPost(JournalType.Manual, "USD");
        Assert.Equal("account_currency", Assert.ThrowsAny<DomainException>(() => usdBank.EnsureCanPost(JournalType.Manual, "KES")).Code);
    }

    [Fact]
    public void Control_account_must_be_postable() =>
        Assert.ThrowsAny<DomainException>(() => Account.Create(CompanyId, "1200", "AR", AccountType.Asset, null, false, true, null));
}
