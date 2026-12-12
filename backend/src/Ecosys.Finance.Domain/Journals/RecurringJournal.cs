using Ecosys.Finance.Domain.Common;

namespace Ecosys.Finance.Domain.Journals;

public enum RecurringStatus
{
    /// <summary>Being prepared or changed. Nothing posts.</summary>
    Draft,

    /// <summary>Approved: posts on each due date.</summary>
    Active,

    /// <summary>Held by a user. Resuming posts the occurrences missed meanwhile.</summary>
    Paused,

    /// <summary>Every occurrence has posted, or the end date has passed.</summary>
    Completed,
}

/// <summary>One line of a recurring journal template, in base currency.</summary>
public sealed record RecurringJournalLine(Guid AccountId, decimal Debit, decimal Credit, Guid? BranchId = null, string? Description = null,
    Guid? CostCentreId = null, Guid? DepartmentId = null, Guid? ProjectId = null)
{
    public Ledger.LineDimensions Dimensions => new(CostCentreId, DepartmentId, ProjectId);
}

/// <summary>
/// A journal that repeats on a schedule: rent, depreciation before Fixed Assets, prepayment releases, standing accruals.
/// The template is approved once by someone other than its author (maker-checker); each occurrence then posts on its
/// due date as a system journal with the key "gl:recurring:{id}:{n}", so no occurrence can post twice.
/// Changing an active template sends it back to draft for approval.
/// </summary>
public sealed class RecurringJournal : ITenantOwned
{
    public const int MaxLines = 100;

    private RecurringJournal() { }

    public static RecurringJournal Create(Guid companyId, string name, string description, string? reference,
        RecurrenceFrequency frequency, int interval, DateOnly startDate, DateOnly? endDate, int? occurrences,
        IReadOnlyList<RecurringJournalLine> lines, string userId, DateTimeOffset now)
    {
        var template = new RecurringJournal
        {
            Id = Guid.NewGuid(),
            CompanyId = companyId,
            Status = RecurringStatus.Draft,
            CreatedBy = Guard.Required(userId, "User", 100),
            CreatedAt = now,
        };
        template.Update(name, description, reference, frequency, interval, startDate, endDate, occurrences, lines);
        return template;
    }

    public Guid Id { get; private set; }
    public Guid TenantId { get; set; }
    public Guid CompanyId { get; private set; }
    public string Name { get; private set; } = null!;
    public string Description { get; private set; } = null!;
    public string? Reference { get; private set; }
    public RecurrenceFrequency Frequency { get; private set; }
    public int Interval { get; private set; }
    public DateOnly StartDate { get; private set; }
    public DateOnly? EndDate { get; private set; }

    /// <summary>Stop after this many occurrences (for example 12 for a year's prepayment release).</summary>
    public int? Occurrences { get; private set; }

    public RecurringStatus Status { get; private set; }

    /// <summary>Occurrences posted so far; also the index of the next one.</summary>
    public int PostedCount { get; private set; }

    public DateOnly? NextRunDate { get; private set; }
    public List<RecurringJournalLine> Lines { get; private set; } = [];

    public string CreatedBy { get; private set; } = null!;
    public DateTimeOffset CreatedAt { get; private set; }
    public string? ApprovedBy { get; private set; }
    public DateTimeOffset? ApprovedAt { get; private set; }
    public DateTimeOffset? LastRunAt { get; private set; }
    public string? LastError { get; private set; }
    public uint Version { get; private set; }

    public decimal Total => Lines.Sum(l => l.Debit);

    public void Update(string name, string description, string? reference, RecurrenceFrequency frequency, int interval,
        DateOnly startDate, DateOnly? endDate, int? occurrences, IReadOnlyList<RecurringJournalLine> lines)
    {
        if (Status == RecurringStatus.Completed)
            throw new DomainException("recurring_completed", "This recurring journal has finished. Create a new one.");
        Recurrence.Validate(startDate, endDate, occurrences, interval);
        if (PostedCount > 0 && (startDate != StartDate || frequency != Frequency || interval != Interval))
            throw new DomainException("validation", "The schedule cannot change once an occurrence has posted. End this one and create a new one.");
        ValidateLines(lines);

        Name = Guard.Required(name, "Name", 100);
        Description = Guard.Required(description, "Description", 500);
        Reference = Guard.Optional(reference, "Reference", 100);
        Frequency = frequency;
        Interval = interval;
        StartDate = startDate;
        EndDate = endDate;
        Occurrences = occurrences;
        Lines = [.. lines];
        Status = RecurringStatus.Draft;
        ApprovedBy = null;
        ApprovedAt = null;
        NextRunDate = ComputeNext();
    }

    /// <summary>Approval by a second person. From then on the template posts on its own.</summary>
    public void Activate(string userId, DateTimeOffset now)
    {
        if (Status != RecurringStatus.Draft)
            throw new DomainException("not_draft", "Only a draft recurring journal can be approved.");
        if (string.Equals(userId, CreatedBy, StringComparison.OrdinalIgnoreCase))
            throw new DomainException("segregation_of_duties", "The person who set up a recurring journal cannot also approve it.");
        ApprovedBy = Guard.Required(userId, "User", 100);
        ApprovedAt = now;
        Status = NextRunDate is null ? RecurringStatus.Completed : RecurringStatus.Active;
    }

    public void Pause()
    {
        if (Status != RecurringStatus.Active)
            throw new DomainException("not_active", "Only an active recurring journal can be paused.");
        Status = RecurringStatus.Paused;
    }

    public void Resume()
    {
        if (Status != RecurringStatus.Paused)
            throw new DomainException("not_paused", "Only a paused recurring journal can be resumed.");
        Status = RecurringStatus.Active;
    }

    /// <summary>Stops the schedule for good. Journals already posted stay.</summary>
    public void End()
    {
        if (Status == RecurringStatus.Completed)
            throw new DomainException("recurring_completed", "This recurring journal has already finished.");
        Status = RecurringStatus.Completed;
        NextRunDate = null;
    }

    public bool IsDue(DateOnly today) => Status == RecurringStatus.Active && NextRunDate is { } next && next <= today;

    public DateOnly OccurrenceDate(int index) => Recurrence.Occurrence(StartDate, Frequency, Interval, index);

    public void RecordPosted(DateTimeOffset now)
    {
        if (Status != RecurringStatus.Active)
            throw new DomainException("not_active", "The recurring journal is not active.");
        PostedCount++;
        LastRunAt = now;
        LastError = null;
        NextRunDate = ComputeNext();
        if (NextRunDate is null) Status = RecurringStatus.Completed;
    }

    public void RecordFailure(string error, DateTimeOffset now)
    {
        LastRunAt = now;
        LastError = error.Length <= 1000 ? error : error[..1000];
    }

    private DateOnly? ComputeNext()
    {
        if (Occurrences is { } max && PostedCount >= max) return null;
        var next = OccurrenceDate(PostedCount);
        return EndDate is { } end && next > end ? null : next;
    }

    private static void ValidateLines(IReadOnlyList<RecurringJournalLine> lines)
    {
        if (lines is null || lines.Count < 2)
            throw new DomainException("validation", "A journal needs at least two lines.");
        if (lines.Count > MaxLines)
            throw new DomainException("validation", $"A recurring journal can have at most {MaxLines} lines.");
        for (var i = 0; i < lines.Count; i++)
        {
            var l = lines[i];
            if (l.AccountId == Guid.Empty)
                throw new DomainException("validation", $"Line {i + 1}: account is required.");
            if (l.Debit < 0 || l.Credit < 0 || (l.Debit == 0) == (l.Credit == 0))
                throw new DomainException("validation", $"Line {i + 1}: enter either a debit or a credit, not both or neither.");
        }
        var debit = lines.Sum(l => l.Debit);
        var credit = lines.Sum(l => l.Credit);
        if (debit != credit)
            throw new DomainException("unbalanced", $"Debits ({debit}) do not equal credits ({credit}).");
    }
}
