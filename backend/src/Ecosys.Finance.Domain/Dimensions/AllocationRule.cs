using Ecosys.Finance.Domain.Common;

namespace Ecosys.Finance.Domain.Dimensions;

/// <summary>How an overhead pool is shared among the targets.</summary>
public enum AllocationBasis
{
    /// <summary>A fixed percentage per target, adding to 100.</summary>
    FixedPercent,

    /// <summary>In proportion to each target's revenue in the period.</summary>
    Revenue,

    /// <summary>In proportion to each target's direct costs (expense accounts whose cost type is not overhead).</summary>
    DirectCost,

    /// <summary>In proportion to each target's labour cost.</summary>
    DirectLabour,
}

/// <summary>A cost centre, department or project that receives a share; the percentage applies to fixed-percent rules only.</summary>
public sealed record AllocationTarget(Guid DimensionId, decimal? Percent = null);

/// <summary>
/// Spreads an overhead pool (rent, administration, head office) from its accounts to cost centres, departments or projects.
/// The pool is what is posted to the source accounts in the period and not yet carried by a target: lines tagged with the
/// source cost centre if one is set, otherwise lines with no dimension of the target type. Running the rule moves the pool
/// onto the targets on the same accounts, so the profit and loss is unchanged and a second run finds nothing left to move.
/// Rules run in sequence order, which allows step-down allocation (service departments first).
/// </summary>
public sealed class AllocationRule : ITenantOwned
{
    public const int MaxTargets = 200;

    private AllocationRule() { }

    public static AllocationRule Create(Guid companyId, string name, int sequence, IReadOnlyList<Guid> sourceAccountIds, Guid? sourceCostCentreId,
        DimensionType targetType, AllocationBasis basis, IReadOnlyList<AllocationTarget> targets, string userId, DateTimeOffset now)
    {
        var rule = new AllocationRule { Id = Guid.NewGuid(), CompanyId = companyId, CreatedBy = userId, CreatedAt = now, IsActive = true };
        rule.Update(name, null, sequence, sourceAccountIds, sourceCostCentreId, targetType, basis, targets, true);
        return rule;
    }

    public Guid Id { get; private set; }
    public Guid TenantId { get; set; }
    public Guid CompanyId { get; private set; }
    public string Name { get; private set; } = null!;
    public string? Description { get; private set; }

    /// <summary>Order in a run of every rule; lower runs first.</summary>
    public int Sequence { get; private set; }

    public List<Guid> SourceAccountIds { get; private set; } = [];
    public Guid? SourceCostCentreId { get; private set; }
    public DimensionType TargetType { get; private set; }
    public AllocationBasis Basis { get; private set; }
    public List<AllocationTarget> Targets { get; private set; } = [];
    public bool IsActive { get; private set; }
    public string CreatedBy { get; private set; } = null!;
    public DateTimeOffset CreatedAt { get; private set; }
    public uint Version { get; private set; }

    public void Update(string name, string? description, int sequence, IReadOnlyList<Guid> sourceAccountIds, Guid? sourceCostCentreId,
        DimensionType targetType, AllocationBasis basis, IReadOnlyList<AllocationTarget> targets, bool isActive)
    {
        if (sourceAccountIds.Count is 0 or > 100) throw new DomainException("validation", "Choose between 1 and 100 source accounts.");
        if (targets.Count is 0 or > MaxTargets) throw new DomainException("validation", $"Choose between 1 and {MaxTargets} targets.");
        if (targets.Select(t => t.DimensionId).Distinct().Count() != targets.Count) throw new DomainException("validation", "A target appears twice.");
        if (sourceCostCentreId is { } source && targetType == DimensionType.CostCentre && targets.Any(t => t.DimensionId == source))
            throw new DomainException("validation", "The source cost centre cannot also be a target.");
        if (basis == AllocationBasis.FixedPercent)
        {
            if (targets.Any(t => t.Percent is not > 0)) throw new DomainException("validation", "Every target needs a percentage above zero.");
            if (targets.Sum(t => t.Percent!.Value) != 100m) throw new DomainException("validation", "The percentages must add up to 100.");
        }
        else if (targets.Any(t => t.Percent is not null))
        {
            throw new DomainException("validation", "Percentages apply only to a fixed-percent rule; other bases share by the period's figures.");
        }

        Name = Guard.Required(name, "Name", 100);
        Description = Guard.Optional(description, "Description", 500);
        Sequence = sequence;
        SourceAccountIds = sourceAccountIds.Distinct().ToList();
        SourceCostCentreId = sourceCostCentreId;
        TargetType = targetType;
        Basis = basis;
        Targets = targets.ToList();
        IsActive = isActive;
    }
}

/// <summary>One posting of a rule for a period. Undoing it reverses the journal; the pool then returns for a fresh run.</summary>
public sealed class AllocationRun : ITenantOwned
{
    private AllocationRun() { }

    public AllocationRun(AllocationRule rule, DateOnly from, DateOnly to, decimal amount, string userId, DateTimeOffset now)
    {
        Id = Guid.NewGuid();
        CompanyId = rule.CompanyId;
        RuleId = rule.Id;
        From = from;
        To = to;
        Amount = amount;
        RunBy = userId;
        RunAt = now;
    }

    public Guid Id { get; private set; }
    public Guid TenantId { get; set; }
    public Guid CompanyId { get; private set; }
    public Guid RuleId { get; private set; }
    public DateOnly From { get; private set; }
    public DateOnly To { get; private set; }
    public decimal Amount { get; private set; }
    public Guid? JournalId { get; private set; }
    public Guid? ReversalJournalId { get; private set; }
    public string RunBy { get; private set; } = null!;
    public DateTimeOffset RunAt { get; private set; }

    public void Posted(Guid journalId) => JournalId = journalId;

    public void Undone(Guid reversalJournalId)
    {
        if (ReversalJournalId is not null) throw new ConflictException("already_undone", "This allocation run has already been undone.");
        ReversalJournalId = reversalJournalId;
    }
}
