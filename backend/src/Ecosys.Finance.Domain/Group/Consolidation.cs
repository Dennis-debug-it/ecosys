using Ecosys.Finance.Domain.Common;

namespace Ecosys.Finance.Domain.Group;

/// <summary>A company in a consolidation group.</summary>
/// <param name="OwnershipPercent">The parent's interest; the rest is non-controlling interest.</param>
/// <param name="HistoricalRate">Rate from the member's base currency to the group currency when control was obtained, for its share capital and reserves.</param>
/// <param name="InvestmentAccountCode">The parent's account holding the investment in this member, eliminated against its equity.</param>
public sealed record ConsolidationMember(Guid CompanyId, decimal OwnershipPercent = 100m, decimal? HistoricalRate = null, string? InvestmentAccountCode = null);

/// <summary>
/// A parent and its subsidiaries, consolidated in the parent's base currency. Members are expected to share the group's
/// chart of account codes, which is how balances are combined.
/// </summary>
public sealed class ConsolidationGroup : ITenantOwned
{
    private ConsolidationGroup() { }

    public static ConsolidationGroup Create(string name, Guid parentCompanyId, string currency, IReadOnlyList<ConsolidationMember> members)
    {
        var group = new ConsolidationGroup { Id = Guid.NewGuid(), ParentCompanyId = parentCompanyId, Currency = Guard.CurrencyCode(currency) };
        group.Update(name, members);
        return group;
    }

    public Guid Id { get; private set; }
    public Guid TenantId { get; set; }
    public string Name { get; private set; } = null!;
    public Guid ParentCompanyId { get; private set; }
    public string Currency { get; private set; } = null!;
    public List<ConsolidationMember> Members { get; private set; } = [];
    public uint Version { get; private set; }

    public void Update(string name, IReadOnlyList<ConsolidationMember> members)
    {
        Name = Guard.Required(name, "Name", 200);
        if (members.Select(m => m.CompanyId).Distinct().Count() != members.Count) throw new DomainException("validation", "A company appears twice.");
        if (members.Any(m => m.OwnershipPercent is <= 0 or > 100)) throw new DomainException("validation", "Ownership is a percentage above 0, up to 100.");
        if (members.Any(m => m.HistoricalRate is <= 0)) throw new DomainException("validation", "Historical rates must be positive.");
        var list = members.Where(m => m.CompanyId != ParentCompanyId).ToList();
        list.Insert(0, new ConsolidationMember(ParentCompanyId));
        Members = list;
    }
}

/// <summary>A line of a group-level adjustment, by account code. Positive is a debit.</summary>
public sealed record ConsolidationAdjustmentLine(string AccountCode, decimal Amount, string? Description = null);

/// <summary>
/// A consolidation adjustment that exists only in the group accounts, such as an unrealised profit elimination.
/// It applies to the consolidation of any period that includes its date.
/// </summary>
public sealed class ConsolidationAdjustment : ITenantOwned
{
    private ConsolidationAdjustment() { }

    public static ConsolidationAdjustment Create(Guid groupId, DateOnly date, string description, IReadOnlyList<ConsolidationAdjustmentLine> lines,
        string userId, DateTimeOffset now)
    {
        if (lines.Count < 2) throw new DomainException("validation", "An adjustment has at least two lines.");
        if (lines.Sum(l => l.Amount) != 0) throw new DomainException("unbalanced", "Adjustment lines must net to zero.");
        if (lines.Any(l => string.IsNullOrWhiteSpace(l.AccountCode) || l.Amount == 0)) throw new DomainException("validation", "Each line needs an account code and an amount.");
        return new ConsolidationAdjustment
        {
            Id = Guid.NewGuid(), GroupId = groupId, Date = date, Description = Guard.Required(description, "Description", 500),
            Lines = [.. lines], CreatedBy = userId, CreatedAt = now,
        };
    }

    public Guid Id { get; private set; }
    public Guid TenantId { get; set; }
    public Guid GroupId { get; private set; }
    public DateOnly Date { get; private set; }
    public string Description { get; private set; } = null!;
    public List<ConsolidationAdjustmentLine> Lines { get; private set; } = [];
    public string CreatedBy { get; private set; } = null!;
    public DateTimeOffset CreatedAt { get; private set; }
}
