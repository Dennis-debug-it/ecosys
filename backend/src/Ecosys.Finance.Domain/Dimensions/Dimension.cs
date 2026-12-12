using Ecosys.Finance.Domain.Common;

namespace Ecosys.Finance.Domain.Dimensions;

public enum DimensionType
{
    CostCentre,
    Department,
    Project,
}

/// <summary>What a project dimension tracks. Contracts and work orders are reported separately in profitability.</summary>
public enum ProjectKind
{
    /// <summary>An internal or customer project.</summary>
    Project,

    /// <summary>A customer contract whose revenue is recognised over time (IFRS 15) from its cost to date.</summary>
    Contract,

    /// <summary>A single job, typically raised by ServiceOps or the CMMS.</summary>
    WorkOrder,
}

public enum ProjectStatus
{
    Planned,
    Active,

    /// <summary>Work is done; late costs and final invoices can still post.</summary>
    Completed,

    /// <summary>Nothing more posts to it.</summary>
    Closed,
}

/// <summary>
/// A cost centre, department or project. Codes are unique per type within a company. A project can belong to a
/// customer and carries its contract value and dates for profitability reporting.
/// </summary>
public sealed class Dimension : ITenantOwned
{
    private Dimension() { }

    public static Dimension Create(Guid companyId, DimensionType type, string code, string name, Guid? parentId, string? managerUserId)
    {
        var dimension = new Dimension
        {
            Id = Guid.NewGuid(),
            CompanyId = companyId,
            Type = type,
            Code = Guard.Required(code, "Code", 30).ToUpperInvariant(),
            IsActive = true,
            ProjectStatus = type == DimensionType.Project ? Dimensions.ProjectStatus.Planned : null,
            ProjectKind = type == DimensionType.Project ? Dimensions.ProjectKind.Project : null,
        };
        dimension.Update(name, parentId, managerUserId, true);
        return dimension;
    }

    public Guid Id { get; private set; }
    public Guid TenantId { get; set; }
    public Guid CompanyId { get; private set; }
    public DimensionType Type { get; private set; }
    public string Code { get; private set; } = null!;
    public string Name { get; private set; } = null!;

    /// <summary>A roll-up parent of the same type, for example a division over several cost centres.</summary>
    public Guid? ParentId { get; private set; }

    /// <summary>The Ecosys user responsible, who sees its budget against actual.</summary>
    public string? ManagerUserId { get; private set; }

    public bool IsActive { get; private set; }

    // Projects
    public Guid? CustomerId { get; private set; }
    public DateOnly? StartDate { get; private set; }
    public DateOnly? EndDate { get; private set; }
    public decimal? ContractValue { get; private set; }
    public ProjectStatus? ProjectStatus { get; private set; }
    public ProjectKind? ProjectKind { get; private set; }

    /// <summary>The latest estimate of total cost to complete a contract, for the percentage of completion.</summary>
    public decimal? EstimatedTotalCost { get; private set; }

    public uint Version { get; private set; }

    public void Update(string name, Guid? parentId, string? managerUserId, bool isActive)
    {
        if (parentId == Id && Id != Guid.Empty) throw new DomainException("validation", "A dimension cannot be its own parent.");
        Name = Guard.Required(name, "Name", 200);
        ParentId = parentId;
        ManagerUserId = Guard.Optional(managerUserId, "Manager", 100);
        IsActive = isActive;
    }

    public void SetProject(Guid? customerId, DateOnly? startDate, DateOnly? endDate, decimal? contractValue, ProjectStatus status,
        ProjectKind kind = Dimensions.ProjectKind.Project, decimal? estimatedTotalCost = null)
    {
        if (Type != DimensionType.Project) throw new DomainException("validation", "Only a project has project details.");
        if (estimatedTotalCost < 0) throw new DomainException("validation", "The estimated total cost cannot be negative.");
        if (kind == Dimensions.ProjectKind.Contract && customerId is null)
            throw new DomainException("validation", "A contract needs a customer.");
        if (startDate is { } s && endDate is { } e && e < s) throw new DomainException("validation", "The project must end on or after its start.");
        if (contractValue < 0) throw new DomainException("validation", "The contract value cannot be negative.");
        ProjectKind = kind;
        EstimatedTotalCost = estimatedTotalCost;
        CustomerId = customerId;
        StartDate = startDate;
        EndDate = endDate;
        ContractValue = contractValue;
        ProjectStatus = status;
    }

    /// <summary>Whether a line may post to it now.</summary>
    public void EnsureCanPost()
    {
        if (!IsActive) throw new DomainException("dimension_inactive", $"{Label} {Code} is inactive.");
        if (ProjectStatus == Dimensions.ProjectStatus.Closed) throw new DomainException("project_closed", $"Project {Code} is closed.");
    }

    public string Label => Type switch
    {
        DimensionType.CostCentre => "Cost centre",
        DimensionType.Department => "Department",
        _ => "Project",
    };
}

/// <summary>An account that needs a dimension on every line, for example expense accounts and a cost centre.</summary>
public sealed class DimensionRule : ITenantOwned
{
    private DimensionRule() { }

    public DimensionRule(Guid companyId, Guid accountId, DimensionType type)
    {
        Id = Guid.NewGuid();
        CompanyId = companyId;
        AccountId = accountId;
        Type = type;
    }

    public Guid Id { get; private set; }
    public Guid TenantId { get; set; }
    public Guid CompanyId { get; private set; }
    public Guid AccountId { get; private set; }
    public DimensionType Type { get; private set; }
}
