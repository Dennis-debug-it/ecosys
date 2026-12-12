using Ecosys.Finance.Domain.Common;
using Ecosys.Finance.Domain.Journals;

namespace Ecosys.Finance.Domain.Trade;

/// <summary>A line of a recurring invoice, as it will appear on each invoice.</summary>
public sealed record RecurringInvoiceLine(
    Guid AccountId,
    string Description,
    decimal Quantity,
    decimal UnitPrice,
    decimal DiscountPercent = 0m,
    Guid? TaxCodeId = null,
    Guid? WithholdingTaxCodeId = null,
    Guid? BranchId = null,
    Guid? CostCentreId = null,
    Guid? DepartmentId = null,
    Guid? ProjectId = null);

/// <summary>
/// A sales invoice raised on a schedule: subscriptions, maintenance contracts, rent receivable. Each occurrence becomes a
/// normal invoice, posted (and sent to eTIMS) on its due date, and optionally emailed to the customer. A run record per
/// occurrence, unique on (template, occurrence), makes a second invoice for the same occurrence impossible.
/// </summary>
public sealed class RecurringInvoice : ITenantOwned
{
    public const int MaxLines = 100;

    private RecurringInvoice() { }

    public static RecurringInvoice Create(Guid companyId, Guid customerId, string name, string? reference, string? description,
        RecurrenceFrequency frequency, int interval, DateOnly startDate, DateOnly? endDate, int? occurrences, bool emailToCustomer,
        IReadOnlyList<RecurringInvoiceLine> lines, string userId, DateTimeOffset now)
    {
        var template = new RecurringInvoice
        {
            Id = Guid.NewGuid(),
            CompanyId = companyId,
            CustomerId = customerId,
            Status = RecurringStatus.Active,
            CreatedBy = Guard.Required(userId, "User", 100),
            CreatedAt = now,
        };
        template.Update(name, reference, description, frequency, interval, startDate, endDate, occurrences, emailToCustomer, lines);
        return template;
    }

    public Guid Id { get; private set; }
    public Guid TenantId { get; set; }
    public Guid CompanyId { get; private set; }
    public Guid CustomerId { get; private set; }
    public string Name { get; private set; } = null!;
    public string? Reference { get; private set; }
    public string? Description { get; private set; }
    public RecurrenceFrequency Frequency { get; private set; }
    public int Interval { get; private set; }
    public DateOnly StartDate { get; private set; }
    public DateOnly? EndDate { get; private set; }
    public int? Occurrences { get; private set; }
    public bool EmailToCustomer { get; private set; }
    public RecurringStatus Status { get; private set; }
    public int PostedCount { get; private set; }
    public DateOnly? NextRunDate { get; private set; }
    public List<RecurringInvoiceLine> Lines { get; private set; } = [];
    public string CreatedBy { get; private set; } = null!;
    public DateTimeOffset CreatedAt { get; private set; }
    public DateTimeOffset? LastRunAt { get; private set; }
    public string? LastError { get; private set; }
    public uint Version { get; private set; }

    public void Update(string name, string? reference, string? description, RecurrenceFrequency frequency, int interval,
        DateOnly startDate, DateOnly? endDate, int? occurrences, bool emailToCustomer, IReadOnlyList<RecurringInvoiceLine> lines)
    {
        if (Status == RecurringStatus.Completed)
            throw new DomainException("recurring_completed", "This recurring invoice has finished. Create a new one.");
        Recurrence.Validate(startDate, endDate, occurrences, interval);
        if (PostedCount > 0 && (startDate != StartDate || frequency != Frequency || interval != Interval))
            throw new DomainException("validation", "The schedule cannot change once an invoice has been raised. End this one and create a new one.");
        if (lines is null || lines.Count == 0)
            throw new DomainException("validation", "An invoice needs at least one line.");
        if (lines.Count > MaxLines)
            throw new DomainException("validation", $"A recurring invoice can have at most {MaxLines} lines.");

        Name = Guard.Required(name, "Name", 100);
        Reference = Guard.Optional(reference, "Reference", 100);
        Description = Guard.Optional(description, "Description", 500);
        Frequency = frequency;
        Interval = interval;
        StartDate = startDate;
        EndDate = endDate;
        Occurrences = occurrences;
        EmailToCustomer = emailToCustomer;
        Lines = [.. lines];
        NextRunDate = ComputeNext();
        if (NextRunDate is null) Status = RecurringStatus.Completed;
    }

    public void Pause()
    {
        if (Status != RecurringStatus.Active)
            throw new DomainException("not_active", "Only an active recurring invoice can be paused.");
        Status = RecurringStatus.Paused;
    }

    public void Resume()
    {
        if (Status != RecurringStatus.Paused)
            throw new DomainException("not_paused", "Only a paused recurring invoice can be resumed.");
        Status = RecurringStatus.Active;
    }

    public void End()
    {
        if (Status == RecurringStatus.Completed)
            throw new DomainException("recurring_completed", "This recurring invoice has already finished.");
        Status = RecurringStatus.Completed;
        NextRunDate = null;
    }

    public bool IsDue(DateOnly today) => Status == RecurringStatus.Active && NextRunDate is { } next && next <= today;

    public void RecordRaised(DateTimeOffset now)
    {
        if (Status != RecurringStatus.Active)
            throw new DomainException("not_active", "The recurring invoice is not active.");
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
        var next = Recurrence.Occurrence(StartDate, Frequency, Interval, PostedCount);
        return EndDate is { } end && next > end ? null : next;
    }
}

/// <summary>The invoice raised for one occurrence of a recurring invoice.</summary>
public sealed class RecurringInvoiceRun : ITenantOwned
{
    private RecurringInvoiceRun() { }

    public RecurringInvoiceRun(Guid templateId, int occurrence, Guid documentId, DateOnly date)
    {
        TemplateId = templateId;
        Occurrence = occurrence;
        DocumentId = documentId;
        Date = date;
    }

    public Guid TenantId { get; set; }
    public Guid TemplateId { get; private set; }
    public int Occurrence { get; private set; }
    public Guid DocumentId { get; private set; }
    public DateOnly Date { get; private set; }
}
