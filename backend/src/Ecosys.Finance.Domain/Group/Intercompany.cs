using Ecosys.Finance.Domain.Common;

namespace Ecosys.Finance.Domain.Group;

/// <summary>The account in a company that holds what it is owed by, or owes to, one other company of the group.</summary>
public sealed class IntercompanyAccount : ITenantOwned
{
    private IntercompanyAccount() { }

    public IntercompanyAccount(Guid companyId, Guid counterpartyCompanyId, Guid accountId)
    {
        if (companyId == counterpartyCompanyId) throw new DomainException("validation", "A company is not its own counterparty.");
        Id = Guid.NewGuid();
        CompanyId = companyId;
        CounterpartyCompanyId = counterpartyCompanyId;
        AccountId = accountId;
    }

    public Guid Id { get; private set; }
    public Guid TenantId { get; set; }
    public Guid CompanyId { get; private set; }
    public Guid CounterpartyCompanyId { get; private set; }
    public Guid AccountId { get; private set; }

    public void Change(Guid accountId) => AccountId = accountId;
}

/// <summary>A base-currency line on one side of an intercompany transaction. Positive is a debit.</summary>
public sealed record IntercompanyLine(Guid AccountId, decimal Amount, string? Description = null, Guid? BranchId = null,
    Guid? CostCentreId = null, Guid? DepartmentId = null, Guid? ProjectId = null);

/// <summary>
/// A transaction between two companies of the group, posted in both at once: a recharge, a loan, a settlement. Each side
/// gives its own lines; the intercompany account line that balances each side is added, and the two must mirror each
/// other at the exchange rate between the companies' base currencies.
/// </summary>
public sealed class IntercompanyTransaction : ITenantOwned
{
    private IntercompanyTransaction() { }

    public static IntercompanyTransaction Create(Guid sourceCompanyId, Guid targetCompanyId, DateOnly date, string description, string? reference,
        IReadOnlyList<IntercompanyLine> sourceLines, IReadOnlyList<IntercompanyLine> targetLines, decimal rate, int sourceDecimals, int targetDecimals,
        string userId, DateTimeOffset now)
    {
        if (sourceCompanyId == targetCompanyId) throw new DomainException("validation", "Choose two different companies.");
        if (sourceLines.Count == 0 || targetLines.Count == 0) throw new DomainException("validation", "Give lines for both companies.");
        if (rate <= 0) throw new DomainException("validation", "The exchange rate must be positive.");
        foreach (var (line, decimals) in sourceLines.Select(l => (l, sourceDecimals)).Concat(targetLines.Select(l => (l, targetDecimals))))
        {
            if (line.Amount == 0 || !Money.HasAtMostDecimals(line.Amount, decimals))
                throw new DomainException("validation", $"Line amounts are non-zero, with at most {decimals} decimals.");
        }
        // The source's intercompany balance moves by the opposite of its lines; the target's must mirror it.
        var sourceIc = -sourceLines.Sum(l => l.Amount);
        var targetIc = -targetLines.Sum(l => l.Amount);
        if (sourceIc == 0) throw new DomainException("validation", "The source lines must not net to zero: the difference is what moves between the companies.");
        var expected = Money.Round(-sourceIc * rate, targetDecimals);
        if (Math.Abs(targetIc - expected) > Money.MinorUnit(targetDecimals))
            throw new DomainException("intercompany_mismatch",
                $"The target's lines must net to {-expected:N2} to mirror the source ({-sourceIc:N2} at {rate}); they net to {-targetIc:N2}.");

        return new IntercompanyTransaction
        {
            Id = Guid.NewGuid(),
            SourceCompanyId = sourceCompanyId,
            TargetCompanyId = targetCompanyId,
            Date = date,
            Description = Guard.Required(description, "Description", 500),
            Reference = Guard.Optional(reference, "Reference", 100),
            SourceLines = [.. sourceLines],
            TargetLines = [.. targetLines],
            ExchangeRate = rate,
            SourceAmount = sourceIc,
            TargetAmount = targetIc,
            CreatedBy = userId,
            CreatedAt = now,
        };
    }

    public Guid Id { get; private set; }
    public Guid TenantId { get; set; }
    public string? Number { get; private set; }
    public Guid SourceCompanyId { get; private set; }
    public Guid TargetCompanyId { get; private set; }
    public DateOnly Date { get; private set; }
    public string Description { get; private set; } = null!;
    public string? Reference { get; private set; }
    public List<IntercompanyLine> SourceLines { get; private set; } = [];
    public List<IntercompanyLine> TargetLines { get; private set; } = [];

    /// <summary>Source base currency to target base currency.</summary>
    public decimal ExchangeRate { get; private set; }

    /// <summary>Debit (positive) or credit to the source's intercompany account, in its base currency.</summary>
    public decimal SourceAmount { get; private set; }

    /// <summary>Debit (positive) or credit to the target's intercompany account, in its base currency.</summary>
    public decimal TargetAmount { get; private set; }

    public Guid? SourceJournalId { get; private set; }
    public Guid? TargetJournalId { get; private set; }
    public string CreatedBy { get; private set; } = null!;
    public DateTimeOffset CreatedAt { get; private set; }

    public void MarkPosted(string number, Guid sourceJournalId, Guid targetJournalId)
    {
        Number = number;
        SourceJournalId = sourceJournalId;
        TargetJournalId = targetJournalId;
    }
}
