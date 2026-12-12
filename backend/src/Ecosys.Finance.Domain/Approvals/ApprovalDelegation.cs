using Ecosys.Finance.Domain.Common;

namespace Ecosys.Finance.Domain.Approvals;

/// <summary>
/// Cover for an approver who is away: for a bounded period the delegate may approve, up to the delegator's approval
/// limit, documents of the chosen types. The delegate still needs the approve permission from Ecosys authentication,
/// and still cannot approve their own documents. Delegation does not chain: a delegate cannot pass it on.
/// </summary>
public sealed class ApprovalDelegation : ITenantOwned
{
    public const int MaxDays = 90;

    private ApprovalDelegation() { }

    public static ApprovalDelegation Create(Guid companyId, string delegatorId, string delegateId, IReadOnlyCollection<ApprovalDocumentType> documentTypes,
        DateOnly startsOn, DateOnly endsOn, string? reason, string createdBy, DateOnly today, DateTimeOffset now)
    {
        delegatorId = Guard.Required(delegatorId, "Delegator", 100);
        delegateId = Guard.Required(delegateId, "Delegate", 100);
        if (string.Equals(delegatorId, delegateId, StringComparison.OrdinalIgnoreCase))
            throw new DomainException("validation", "An approver cannot delegate to themselves.");
        if (endsOn < startsOn)
            throw new DomainException("validation", "The delegation must end on or after its start.");
        if (endsOn < today)
            throw new DomainException("validation", "The delegation would already have ended.");
        if (endsOn.DayNumber - startsOn.DayNumber + 1 > MaxDays)
            throw new DomainException("validation", $"A delegation may last at most {MaxDays} days; create a new one to extend it.");
        return new ApprovalDelegation
        {
            Id = Guid.NewGuid(),
            CompanyId = companyId,
            DelegatorId = delegatorId,
            DelegateId = delegateId,
            DocumentTypes = documentTypes.Distinct().Order().ToList(),
            StartsOn = startsOn,
            EndsOn = endsOn,
            Reason = Guard.Optional(reason, "Reason", 500),
            CreatedBy = createdBy,
            CreatedAt = now,
        };
    }

    public Guid Id { get; private set; }
    public Guid TenantId { get; set; }
    public Guid CompanyId { get; private set; }
    public string DelegatorId { get; private set; } = null!;
    public string DelegateId { get; private set; } = null!;

    /// <summary>Empty means every document type.</summary>
    public List<ApprovalDocumentType> DocumentTypes { get; private set; } = [];

    public DateOnly StartsOn { get; private set; }
    public DateOnly EndsOn { get; private set; }
    public string? Reason { get; private set; }
    public string CreatedBy { get; private set; } = null!;
    public DateTimeOffset CreatedAt { get; private set; }
    public string? RevokedBy { get; private set; }
    public DateTimeOffset? RevokedAt { get; private set; }

    public bool Covers(ApprovalDocumentType type, DateOnly date) =>
        RevokedAt is null && date >= StartsOn && date <= EndsOn && (DocumentTypes.Count == 0 || DocumentTypes.Contains(type));

    public void Revoke(string userId, DateTimeOffset now)
    {
        if (RevokedAt is not null) throw new ConflictException("already_revoked", "This delegation was already revoked.");
        RevokedBy = userId;
        RevokedAt = now;
    }
}

/// <summary>A record of each approval made under a delegation, for the audit trail and the delegator's review.</summary>
public sealed class DelegatedApproval : ITenantOwned
{
    private DelegatedApproval() { }

    public DelegatedApproval(Guid companyId, Guid delegationId, ApprovalDocumentType documentType, Guid? documentId, decimal amount,
        string approvedBy, string onBehalfOf, DateTimeOffset now)
    {
        Id = Guid.NewGuid();
        CompanyId = companyId;
        DelegationId = delegationId;
        DocumentType = documentType;
        DocumentId = documentId;
        Amount = amount;
        ApprovedBy = approvedBy;
        OnBehalfOf = onBehalfOf;
        ApprovedAt = now;
    }

    public Guid Id { get; private set; }
    public Guid TenantId { get; set; }
    public Guid CompanyId { get; private set; }
    public Guid DelegationId { get; private set; }
    public ApprovalDocumentType DocumentType { get; private set; }
    public Guid? DocumentId { get; private set; }
    public decimal Amount { get; private set; }
    public string ApprovedBy { get; private set; } = null!;
    public string OnBehalfOf { get; private set; } = null!;
    public DateTimeOffset ApprovedAt { get; private set; }
}
