using Ecosys.Finance.Domain.Dimensions;
using Ecosys.Finance.Domain.Journals;
using Ecosys.Finance.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace Ecosys.Finance.Infrastructure.Reporting;

/// <summary>
/// Narrows a report to the lines of a branch, cost centre, department or project. A dimension with children (a division
/// over cost centres) includes them.
/// </summary>
public sealed record LineFilter(Guid? BranchId = null, Guid? CostCentreId = null, Guid? DepartmentId = null, Guid? ProjectId = null)
{
    public static readonly LineFilter None = new();

    public bool IsEmpty => BranchId is null && CostCentreId is null && DepartmentId is null && ProjectId is null;

    /// <summary>The filter with each dimension expanded to itself and its descendants.</summary>
    public async Task<ResolvedLineFilter> ResolveAsync(FinanceDbContext db, Guid companyId, CancellationToken ct)
    {
        if (IsEmpty) return ResolvedLineFilter.None;
        var all = CostCentreId is null && DepartmentId is null && ProjectId is null
            ? []
            : await db.Dimensions.AsNoTracking().Where(d => d.CompanyId == companyId).Select(d => new { d.Id, d.ParentId, d.Type }).ToListAsync(ct);

        List<Guid>? Expand(Guid? root, DimensionType type)
        {
            if (root is not { } id) return null;
            if (!all.Any(d => d.Id == id && d.Type == type)) throw new Domain.Common.NotFoundException(type.ToString(), id);
            var result = new List<Guid> { id };
            for (var i = 0; i < result.Count; i++)
                result.AddRange(all.Where(d => d.ParentId == result[i] && !result.Contains(d.Id)).Select(d => d.Id));
            return result;
        }

        return new ResolvedLineFilter(BranchId, Expand(CostCentreId, DimensionType.CostCentre), Expand(DepartmentId, DimensionType.Department),
            Expand(ProjectId, DimensionType.Project));
    }
}

public sealed record ResolvedLineFilter(Guid? BranchId, List<Guid>? CostCentres, List<Guid>? Departments, List<Guid>? Projects)
{
    public static readonly ResolvedLineFilter None = new(null, null, null, null);

    public IQueryable<JournalLine> Apply(IQueryable<JournalLine> lines)
    {
        if (BranchId is { } branch) lines = lines.Where(l => l.BranchId == branch);
        if (CostCentres is { } c) lines = lines.Where(l => l.CostCentreId != null && c.Contains(l.CostCentreId.Value));
        if (Departments is { } d) lines = lines.Where(l => l.DepartmentId != null && d.Contains(l.DepartmentId.Value));
        if (Projects is { } p) lines = lines.Where(l => l.ProjectId != null && p.Contains(l.ProjectId.Value));
        return lines;
    }

    public bool Matches(Guid? branchId, Guid? costCentreId, Guid? departmentId, Guid? projectId) =>
        (BranchId is null || branchId == BranchId)
        && (CostCentres is null || costCentreId is { } c && CostCentres.Contains(c))
        && (Departments is null || departmentId is { } d && Departments.Contains(d))
        && (Projects is null || projectId is { } p && Projects.Contains(p));
}
