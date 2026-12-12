namespace Ecosys.Finance.Domain.Ledger;

/// <summary>
/// The analysis a line carries besides its account and branch: cost centre, department and project. Typed columns, not a
/// free-form bag, so every report filters on an index and the database checks each one exists.
/// </summary>
public readonly record struct LineDimensions(Guid? CostCentreId = null, Guid? DepartmentId = null, Guid? ProjectId = null)
{
    public static readonly LineDimensions None = default;

    public bool IsEmpty => CostCentreId is null && DepartmentId is null && ProjectId is null;

    public IEnumerable<Guid> Ids()
    {
        if (CostCentreId is { } c) yield return c;
        if (DepartmentId is { } d) yield return d;
        if (ProjectId is { } p) yield return p;
    }
}
