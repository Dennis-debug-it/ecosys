using Ecosys.Finance.Domain.Common;

namespace Ecosys.Finance.Domain.Budgets;

public enum BudgetKind
{
    /// <summary>The plan the year is measured against.</summary>
    Budget,

    /// <summary>The current expectation for the year, revised as it goes: actual months plus forecast months.</summary>
    Forecast,
}

public enum BudgetStatus
{
    Draft,
    Submitted,
    Approved,

    /// <summary>A later approved revision replaced it. Kept for comparison and audit.</summary>
    Superseded,
}

/// <summary>
/// One budgeted account, optionally for a branch, cost centre, department or project, with an amount per period of the
/// fiscal year. Amounts are in base currency, positive in the account's normal direction: revenue and expenses are both
/// entered as positive numbers.
/// </summary>
public sealed record BudgetLine(
    Guid AccountId,
    List<decimal> Amounts,
    Guid? BranchId = null,
    Guid? CostCentreId = null,
    Guid? DepartmentId = null,
    Guid? ProjectId = null)
{
    public decimal Total => Amounts.Sum();

    public (Guid, Guid?, Guid?, Guid?, Guid?) Key => (AccountId, BranchId, CostCentreId, DepartmentId, ProjectId);
}

/// <summary>
/// A budget or forecast for one fiscal year. It is prepared as a draft, submitted, and approved by someone other than
/// its preparer. Changes after approval are made in a revision, which supersedes the approved version when it is itself
/// approved; every version is kept.
/// </summary>
public sealed class Budget : ITenantOwned
{
    public const int MaxLines = 5000;

    private Budget() { }

    public static Budget Create(Guid companyId, Guid fiscalYearId, BudgetKind kind, string name, int periodCount, string? notes, string userId, DateTimeOffset now) =>
        new()
        {
            Id = Guid.NewGuid(),
            CompanyId = companyId,
            FiscalYearId = fiscalYearId,
            Kind = kind,
            Name = Guard.Required(name, "Name", 100),
            Revision = 1,
            PeriodCount = periodCount,
            Notes = Guard.Optional(notes, "Notes", 2000),
            Status = BudgetStatus.Draft,
            CreatedBy = userId,
            CreatedAt = now,
        };

    public Guid Id { get; private set; }
    public Guid TenantId { get; set; }
    public Guid CompanyId { get; private set; }
    public Guid FiscalYearId { get; private set; }
    public BudgetKind Kind { get; private set; }
    public string Name { get; private set; } = null!;
    public int Revision { get; private set; }
    public Guid? RevisionOf { get; private set; }
    public int PeriodCount { get; private set; }
    public string? Notes { get; private set; }
    public BudgetStatus Status { get; private set; }
    public List<BudgetLine> Lines { get; private set; } = [];

    /// <summary>For a rolled-forward forecast: periods ending on or before this date hold actuals.</summary>
    public DateOnly? ActualsThrough { get; private set; }

    public string CreatedBy { get; private set; } = null!;
    public DateTimeOffset CreatedAt { get; private set; }
    public string? SubmittedBy { get; private set; }
    public DateTimeOffset? SubmittedAt { get; private set; }
    public string? ApprovedBy { get; private set; }
    public DateTimeOffset? ApprovedAt { get; private set; }
    public string? ReturnReason { get; private set; }
    public DateTimeOffset? SupersededAt { get; private set; }
    public uint Version { get; private set; }

    public decimal Total => Lines.Sum(l => l.Total);

    public void Update(string name, string? notes)
    {
        EnsureDraft();
        Name = Guard.Required(name, "Name", 100);
        Notes = Guard.Optional(notes, "Notes", 2000);
    }

    public void SetLines(IReadOnlyList<BudgetLine> lines, int decimals)
    {
        EnsureDraft();
        if (lines.Count > MaxLines) throw new DomainException("validation", $"A budget can have at most {MaxLines} lines.");
        var seen = new HashSet<(Guid, Guid?, Guid?, Guid?, Guid?)>();
        for (var i = 0; i < lines.Count; i++)
        {
            var line = lines[i];
            if (line.AccountId == Guid.Empty) throw new DomainException("validation", $"Line {i + 1}: account is required.");
            if (line.Amounts.Count != PeriodCount)
                throw new DomainException("validation", $"Line {i + 1}: give {PeriodCount} period amounts, one for each period of the year.");
            if (line.Amounts.Any(a => !Money.HasAtMostDecimals(a, decimals)))
                throw new DomainException("validation", $"Line {i + 1}: amounts have at most {decimals} decimal places.");
            if (!seen.Add(line.Key))
                throw new DomainException("validation", $"Line {i + 1}: the same account and dimensions appear twice; combine them.");
        }
        Lines = lines.Select(l => l with { Amounts = [.. l.Amounts] }).ToList();
    }

    public void Submit(string userId, DateTimeOffset now)
    {
        EnsureDraft();
        if (Lines.Count == 0) throw new DomainException("validation", "Add lines before submitting.");
        Status = BudgetStatus.Submitted;
        SubmittedBy = userId;
        SubmittedAt = now;
        ReturnReason = null;
    }

    public void Return(string reason)
    {
        if (Status != BudgetStatus.Submitted) throw new DomainException("not_submitted", "Only a submitted budget can be returned.");
        ReturnReason = Guard.Required(reason, "Reason", 500);
        Status = BudgetStatus.Draft;
        SubmittedBy = null;
        SubmittedAt = null;
    }

    public void Approve(string userId, DateTimeOffset now)
    {
        if (Status != BudgetStatus.Submitted) throw new DomainException("not_submitted", "Submit the budget before approving it.");
        if (string.Equals(userId, CreatedBy, StringComparison.OrdinalIgnoreCase) || string.Equals(userId, SubmittedBy, StringComparison.OrdinalIgnoreCase))
            throw new DomainException("segregation_of_duties", "The person who prepared or submitted a budget cannot also approve it.");
        Status = BudgetStatus.Approved;
        ApprovedBy = userId;
        ApprovedAt = now;
    }

    public void Supersede(DateTimeOffset now)
    {
        if (Status != BudgetStatus.Approved) throw new InvalidOperationException("Only an approved budget is superseded.");
        Status = BudgetStatus.Superseded;
        SupersededAt = now;
    }

    /// <summary>A new draft revision with the same lines, to change an approved (or superseded) version.</summary>
    public Budget Revise(string userId, DateTimeOffset now)
    {
        if (Status is BudgetStatus.Draft or BudgetStatus.Submitted)
            throw new DomainException("validation", "Change the draft itself; revisions are made from approved versions.");
        return new Budget
        {
            Id = Guid.NewGuid(),
            CompanyId = CompanyId,
            FiscalYearId = FiscalYearId,
            Kind = Kind,
            Name = Name,
            Revision = Revision + 1,
            RevisionOf = Id,
            PeriodCount = PeriodCount,
            Notes = Notes,
            Status = BudgetStatus.Draft,
            Lines = Lines.Select(l => l with { Amounts = [.. l.Amounts] }).ToList(),
            ActualsThrough = ActualsThrough,
            CreatedBy = userId,
            CreatedAt = now,
        };
    }

    /// <summary>For a forecast revision: the periods through the date now hold actuals.</summary>
    public void SetActualsThrough(DateOnly date)
    {
        EnsureDraft();
        if (Kind != BudgetKind.Forecast) throw new DomainException("validation", "Only a forecast is rolled forward with actuals.");
        ActualsThrough = date;
    }

    public void EnsureDraft()
    {
        if (Status != BudgetStatus.Draft)
            throw new DomainException("not_draft", $"This {Kind.ToString().ToLowerInvariant()} is {Status.ToString().ToLowerInvariant()}; make a revision to change it.");
    }
}
