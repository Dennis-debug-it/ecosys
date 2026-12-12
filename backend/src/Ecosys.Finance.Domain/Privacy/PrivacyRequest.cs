using Ecosys.Finance.Domain.Common;

namespace Ecosys.Finance.Domain.Privacy;

public enum PrivacySubject
{
    /// <summary>A customer or supplier: subject reference is the party id.</summary>
    Party,

    /// <summary>A person who uses the system (an employee claimant, approver or preparer): subject reference is their user id.</summary>
    User,
}

public enum PrivacyAction
{
    /// <summary>A copy of the personal data held was produced (right of access, section 26 of the Data Protection Act 2019).</summary>
    Export,

    /// <summary>Email, phone and address were erased, with the emails sent to them; the tax record is kept.</summary>
    ContactErasure,

    /// <summary>Everything identifying the party was erased after the retention period.</summary>
    Anonymisation,
}

/// <summary>
/// The register of data subject requests acted on, kept to show accountability to the Data Protection Commissioner.
/// It holds the subject's id, not their name, so it stays valid after anonymisation.
/// </summary>
public sealed class PrivacyRequest : ITenantOwned
{
    private PrivacyRequest() { }

    public static PrivacyRequest Record(Guid companyId, PrivacySubject subject, string subjectRef, PrivacyAction action, string? reason, string summary,
        string userId, DateTimeOffset now) => new()
    {
        Id = Guid.NewGuid(),
        CompanyId = companyId,
        Subject = subject,
        SubjectRef = Guard.Required(subjectRef, "Subject", 200),
        Action = action,
        Reason = Guard.Optional(reason, "Reason", 500),
        Summary = Guard.Required(summary, "Summary", 1000),
        PerformedBy = Guard.Required(userId, "User", 100),
        PerformedAt = now,
    };

    public Guid Id { get; private set; }
    public Guid TenantId { get; set; }
    public Guid CompanyId { get; private set; }
    public PrivacySubject Subject { get; private set; }
    public string SubjectRef { get; private set; } = null!;
    public PrivacyAction Action { get; private set; }

    /// <summary>Why: for example "Customer request by email, 3 March" or "Retention period ended".</summary>
    public string? Reason { get; private set; }

    /// <summary>What was produced or changed, in counts.</summary>
    public string Summary { get; private set; } = null!;

    public string PerformedBy { get; private set; } = null!;
    public DateTimeOffset PerformedAt { get; private set; }
}
