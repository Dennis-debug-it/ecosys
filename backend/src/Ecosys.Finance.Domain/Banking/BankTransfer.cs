using Ecosys.Finance.Domain.Common;
using Ecosys.Finance.Domain.Journals;

namespace Ecosys.Finance.Domain.Banking;

/// <summary>
/// Money moved between two of the company's own accounts. Between currencies, each side is converted at
/// its own rate and any base-currency difference is an exchange gain or loss.
/// </summary>
public sealed class BankTransfer : ITenantOwned
{
    private BankTransfer() { }

    public static BankTransfer Create(BankAccount from, BankAccount to, DateOnly date, decimal amount, decimal toAmount,
        decimal fromRate, decimal toRate, string? reference, string? description, string userId, DateTimeOffset now,
        int fromDecimals, int toDecimals)
    {
        from.EnsureActive();
        to.EnsureActive();
        if (from.Id == to.Id)
            throw new DomainException("validation", "A transfer needs two different accounts.");
        if (from.CompanyId != to.CompanyId)
            throw new DomainException("validation", "Both accounts must belong to the same company.");
        if (amount <= 0 || toAmount <= 0)
            throw new DomainException("validation", "Transfer amounts must be greater than zero.");
        if (!Money.HasAtMostDecimals(amount, fromDecimals) || !Money.HasAtMostDecimals(toAmount, toDecimals))
            throw new DomainException("validation", "An amount has more decimal places than its currency allows.");
        if (from.CurrencyCode == to.CurrencyCode && amount != toAmount)
            throw new DomainException("validation", "A transfer within one currency moves the same amount out and in.");
        if (fromRate <= 0 || toRate <= 0)
            throw new DomainException("validation", "Exchange rates must be greater than zero.");

        return new BankTransfer
        {
            Id = Guid.NewGuid(),
            CompanyId = from.CompanyId,
            FromBankAccountId = from.Id,
            ToBankAccountId = to.Id,
            Date = date,
            Amount = amount,
            ToAmount = toAmount,
            FromRate = fromRate,
            ToRate = toRate,
            Reference = Guard.Optional(reference, "Reference", 100),
            Description = Guard.Optional(description, "Description", 500),
            CreatedBy = userId,
            CreatedAt = now,
        };
    }

    public Guid Id { get; private set; }
    public Guid TenantId { get; set; }
    public Guid CompanyId { get; private set; }
    public string? Number { get; private set; }
    public Guid FromBankAccountId { get; private set; }
    public Guid ToBankAccountId { get; private set; }
    public DateOnly Date { get; private set; }

    /// <summary>Paid out of the source account, in its currency.</summary>
    public decimal Amount { get; private set; }

    /// <summary>Received into the destination account, in its currency.</summary>
    public decimal ToAmount { get; private set; }

    public decimal FromRate { get; private set; }
    public decimal ToRate { get; private set; }
    public string? Reference { get; private set; }
    public string? Description { get; private set; }
    public Guid? JournalId { get; private set; }
    public string CreatedBy { get; private set; } = null!;
    public DateTimeOffset CreatedAt { get; private set; }

    public IReadOnlyList<JournalLineSpec> BuildJournal(BankAccount from, BankAccount to, string baseCurrency, int baseDecimals, Guid? exchangeAccountId)
    {
        var memo = Reference ?? Description;
        var lines = new List<JournalLineSpec>
        {
            new(to.GlAccountId, ToAmount, 0m, to.CurrencyCode, ToRate, null, memo),
            new(from.GlAccountId, 0m, Amount, from.CurrencyCode, FromRate, null, memo),
        };
        var difference = Money.Round(ToAmount * ToRate, baseDecimals) - Money.Round(Amount * FromRate, baseDecimals);
        if (difference != 0 && from.CurrencyCode != to.CurrencyCode)
        {
            var account = exchangeAccountId
                ?? throw new DomainException("exchange_account_missing", "Set the company's exchange gain or loss account for transfers between currencies.");
            // More base value arrived than left: a gain (credit). Less: a loss (debit).
            lines.Add(difference > 0
                ? new JournalLineSpec(account, 0m, difference, baseCurrency, 1m, null, "Exchange difference on transfer")
                : new JournalLineSpec(account, -difference, 0m, baseCurrency, 1m, null, "Exchange difference on transfer"));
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

    /// <summary>Cancels the transfer; the caller posts the reversing journal.</summary>
    public void Void(string userId, string reason, DateOnly date)
    {
        if (JournalId is null) throw new DomainException("not_posted", "Only a posted transfer can be voided.");
        if (IsVoided) throw new ConflictException("already_voided", $"{Number} is already voided.");
        if (date < Date) throw new DomainException("validation", "A void cannot be dated before the original.");
        VoidReason = Guard.Required(reason, "Reason", 500);
        VoidedBy = userId;
        VoidDate = date;
    }
}
