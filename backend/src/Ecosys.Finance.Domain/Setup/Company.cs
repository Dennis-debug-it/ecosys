using Ecosys.Finance.Domain.Common;

namespace Ecosys.Finance.Domain.Setup;

/// <summary>A legal entity with its own books, inside a tenant.</summary>
public sealed class Company : ITenantOwned
{
    private Company() { }

    public static Company Create(string code, string name, string baseCurrency, string? taxPin, DateTimeOffset now) => new()
    {
        Id = Guid.NewGuid(),
        Code = Guard.Required(code, "Company code", 20).ToUpperInvariant(),
        Name = Guard.Required(name, "Company name", 200),
        BaseCurrency = Guard.CurrencyCode(baseCurrency),
        TaxPin = Guard.Optional(taxPin, "Tax PIN", 20)?.ToUpperInvariant(),
        CreatedAt = now,
    };

    public Guid Id { get; private set; }
    public Guid TenantId { get; set; }
    public string Code { get; private set; } = null!;
    public string Name { get; private set; } = null!;

    /// <summary>Functional currency. Fixed once the company exists: every base amount is in it.</summary>
    public string BaseCurrency { get; private set; } = null!;

    /// <summary>KRA PIN or equivalent tax identifier.</summary>
    public string? TaxPin { get; private set; }

    /// <summary>Account that absorbs base-currency rounding differences from currency conversion.</summary>
    public Guid? RoundingAccountId { get; private set; }

    /// <summary>Default receivables control account for new customers.</summary>
    public Guid? ReceivablesAccountId { get; private set; }

    /// <summary>Default payables control account for new suppliers.</summary>
    public Guid? PayablesAccountId { get; private set; }

    /// <summary>Year-end close moves profit or loss here.</summary>
    public Guid? RetainedEarningsAccountId { get; private set; }

    /// <summary>Realised and unrealised exchange differences.</summary>
    public Guid? ExchangeGainLossAccountId { get; private set; }

    /// <summary>Holds receipts that cannot yet be matched, such as unidentified M-Pesa payments.</summary>
    public Guid? SuspenseAccountId { get; private set; }

    /// <summary>Appointed by KRA as a withholding VAT agent: withholds VAT when paying suppliers.</summary>
    public bool IsWithholdingVatAgent { get; private set; }

    /// <summary>Withholding VAT code applied to supplier payments when the company is an agent.</summary>
    public Guid? WithholdingVatTaxCodeId { get; private set; }

    public CompanyAccounts Accounts => new(ReceivablesAccountId, PayablesAccountId, RetainedEarningsAccountId,
        ExchangeGainLossAccountId, SuspenseAccountId, RoundingAccountId);

    public DateTimeOffset CreatedAt { get; private set; }

    public void Rename(string name) => Name = Guard.Required(name, "Company name", 200);

    public void SetTaxPin(string? taxPin) => TaxPin = Guard.Optional(taxPin, "Tax PIN", 20)?.ToUpperInvariant();

    public void SetRoundingAccount(Guid? accountId) => RoundingAccountId = accountId;

    public void SetAccounts(CompanyAccounts accounts)
    {
        ReceivablesAccountId = accounts.Receivables;
        PayablesAccountId = accounts.Payables;
        RetainedEarningsAccountId = accounts.RetainedEarnings;
        ExchangeGainLossAccountId = accounts.ExchangeGainLoss;
        SuspenseAccountId = accounts.Suspense;
        RoundingAccountId = accounts.Rounding;
    }

    public void SetWithholdingVatAgent(bool isAgent, Guid? taxCodeId)
    {
        if (isAgent && taxCodeId is null)
            throw new DomainException("validation", "A withholding VAT agent needs a withholding VAT tax code.");
        IsWithholdingVatAgent = isAgent;
        WithholdingVatTaxCodeId = isAgent ? taxCodeId : null;
    }
}
