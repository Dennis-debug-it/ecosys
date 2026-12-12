using Ecosys.Finance.Domain.Common;

namespace Ecosys.Finance.Domain.Banking;

public sealed record BankOpeningItemSpec(DateOnly Date, string Description, decimal Amount, string? Reference = null);

/// <summary>
/// The bank reconciliation at cut-over to Ecosys Finance: the bank's own balance on the cut-over date and the
/// items in the books that the bank had not yet processed. A positive item is a receipt the bank had not yet
/// credited; a negative item is a payment (a cheque) not yet presented. The book balance at cut-over must equal
/// the statement balance plus the items. The cut-over date is the last day in the old system. Ledger lines up to it,
/// and the migrated opening balances journal, then count as cleared, and each item clears when a later statement
/// line is matched to it.
/// </summary>
public sealed class BankOpeningPosition : ITenantOwned
{
    public const int MaxItems = 2000;

    private readonly List<BankOpeningItem> _items = [];

    private BankOpeningPosition() { }

    public static BankOpeningPosition Create(BankAccount bank, DateOnly cutOverDate, decimal statementBalance,
        IReadOnlyList<BankOpeningItemSpec> items, int decimals, string userId, DateTimeOffset now)
    {
        Guard.Date(cutOverDate, "Cut-over date");
        if (bank.ReconciledTo is not null)
            throw new ConflictException("already_reconciled", "This bank account already has a completed reconciliation, so its opening position can no longer be set.");
        if (!Money.HasAtMostDecimals(statementBalance, decimals))
            throw new DomainException("validation", $"Statement balance must have at most {decimals} decimal places.");
        if (items.Count > MaxItems) throw new DomainException("validation", $"An opening position can have at most {MaxItems} items.");

        var position = new BankOpeningPosition
        {
            Id = Guid.NewGuid(),
            CompanyId = bank.CompanyId,
            BankAccountId = bank.Id,
            CutOverDate = cutOverDate,
            StatementBalance = statementBalance,
            CreatedBy = Guard.Required(userId, "User", 100),
            CreatedAt = now,
        };
        var number = 0;
        foreach (var spec in items)
        {
            number++;
            if (spec.Amount == 0 || !Money.HasAtMostDecimals(spec.Amount, decimals))
                throw new DomainException("validation", $"Item {number}: amount must be non-zero with at most {decimals} decimal places.");
            Guard.Date(spec.Date, $"Item {number} date");
            if (spec.Date > cutOverDate)
                throw new DomainException("validation", $"Item {number} is dated after the cut-over date; enter it as an ordinary receipt or payment.");
            position._items.Add(new BankOpeningItem(position, number, spec.Date, Guard.Optional(spec.Reference, $"Item {number} reference", 100),
                Guard.Required(spec.Description, $"Item {number} description", 500), spec.Amount));
        }
        return position;
    }

    public Guid Id { get; private set; }
    public Guid TenantId { get; set; }
    public Guid CompanyId { get; private set; }
    public Guid BankAccountId { get; private set; }
    public DateOnly CutOverDate { get; private set; }

    /// <summary>The balance on the bank's own statement at the end of the cut-over date.</summary>
    public decimal StatementBalance { get; private set; }

    public string CreatedBy { get; private set; } = null!;
    public DateTimeOffset CreatedAt { get; private set; }
    public IReadOnlyList<BankOpeningItem> Items => _items;

    /// <summary>What the books should show at cut-over: the bank's balance plus receipts not yet credited, less payments not yet presented.</summary>
    public decimal ExpectedBookBalance => StatementBalance + _items.Sum(i => i.Amount);

    /// <summary>Refuses a position whose items do not explain the difference between the books and the bank.</summary>
    public void EnsureAgreesWith(decimal bookBalance, string currency)
    {
        if (bookBalance != ExpectedBookBalance)
            throw new DomainException("opening_out_of_balance",
                $"The books show {bookBalance} {currency} at cut-over ({CutOverDate:yyyy-MM-dd}), but the statement balance and the uncleared items give {ExpectedBookBalance} {currency}. "
                + $"The difference is {bookBalance - ExpectedBookBalance} {currency}.");
    }
}

/// <summary>A receipt or payment in the books at cut-over that the bank had not yet processed.</summary>
public sealed class BankOpeningItem : ITenantOwned
{
    private BankOpeningItem() { }

    internal BankOpeningItem(BankOpeningPosition position, int lineNumber, DateOnly date, string? reference, string description, decimal amount)
    {
        Id = Guid.NewGuid();
        PositionId = position.Id;
        BankAccountId = position.BankAccountId;
        LineNumber = lineNumber;
        Date = date;
        Reference = reference;
        Description = description;
        Amount = amount;
    }

    public Guid Id { get; private set; }
    public Guid TenantId { get; set; }
    public Guid PositionId { get; private set; }
    public Guid BankAccountId { get; private set; }
    public int LineNumber { get; private set; }
    public DateOnly Date { get; private set; }
    public string? Reference { get; private set; }
    public string Description { get; private set; } = null!;

    /// <summary>Positive for a receipt not yet credited by the bank, negative for a payment not yet presented.</summary>
    public decimal Amount { get; private set; }
}
