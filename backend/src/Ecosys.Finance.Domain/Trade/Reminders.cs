using Ecosys.Finance.Domain.Common;

namespace Ecosys.Finance.Domain.Trade;

/// <summary>
/// Automated payment reminders for a company. Each stage is a number of days relative to the due date (negative: before it),
/// so the default -3, 7, 30 sends a courtesy note three days before, then reminders a week and a month overdue.
/// Each invoice gets each stage at most once.
/// </summary>
public sealed class ReminderSettings : ITenantOwned
{
    public static readonly IReadOnlyList<int> DefaultStages = [-3, 7, 30];

    private ReminderSettings() { }

    public static ReminderSettings Create(Guid companyId) => new()
    {
        Id = Guid.NewGuid(),
        CompanyId = companyId,
        Enabled = false,
        Stages = [.. DefaultStages],
        MinimumAmount = 0m,
    };

    public Guid Id { get; private set; }
    public Guid TenantId { get; set; }
    public Guid CompanyId { get; private set; }
    public bool Enabled { get; private set; }
    public List<int> Stages { get; private set; } = [];

    /// <summary>Invoices with less than this outstanding (in their currency) are not chased.</summary>
    public decimal MinimumAmount { get; private set; }

    /// <summary>Added to every reminder, for example how to pay: Paybill number and account.</summary>
    public string? PaymentInstructions { get; private set; }

    /// <summary>Customers excluded from automated reminders (disputes, key accounts handled personally).</summary>
    public List<Guid> ExcludedCustomerIds { get; private set; } = [];

    public void Configure(bool enabled, IReadOnlyList<int> stages, decimal minimumAmount, string? paymentInstructions, IReadOnlyList<Guid>? excluded)
    {
        var list = (stages ?? []).Distinct().Order().ToList();
        if (enabled && list.Count == 0)
            throw new DomainException("validation", "Give at least one reminder stage.");
        if (list.Count > 10 || list.Any(s => s is < -60 or > 365))
            throw new DomainException("validation", "Up to 10 stages, each between 60 days before and 365 days after the due date.");
        if (minimumAmount < 0)
            throw new DomainException("validation", "The minimum amount cannot be negative.");
        Enabled = enabled;
        Stages = list;
        MinimumAmount = minimumAmount;
        PaymentInstructions = Guard.Optional(paymentInstructions, "Payment instructions", 1000);
        ExcludedCustomerIds = [.. (excluded ?? []).Distinct()];
    }
}

/// <summary>A reminder stage sent for an invoice. Unique per invoice and stage.</summary>
public sealed class ReminderLog : ITenantOwned
{
    private ReminderLog() { }

    public ReminderLog(Guid companyId, Guid documentId, Guid customerId, int stage, Guid emailId, DateOnly sentOn)
    {
        Id = Guid.NewGuid();
        CompanyId = companyId;
        DocumentId = documentId;
        CustomerId = customerId;
        Stage = stage;
        EmailId = emailId;
        SentOn = sentOn;
    }

    public Guid Id { get; private set; }
    public Guid TenantId { get; set; }
    public Guid CompanyId { get; private set; }
    public Guid DocumentId { get; private set; }
    public Guid CustomerId { get; private set; }
    public int Stage { get; private set; }
    public Guid EmailId { get; private set; }
    public DateOnly SentOn { get; private set; }
}
