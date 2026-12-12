using Ecosys.Finance.Domain.Common;

namespace Ecosys.Finance.Domain.Approvals;

public enum ApprovalDocumentType
{
    ManualJournal,
    SupplierBill,
    SupplierPayment,
}

/// <summary>
/// The largest document, in base currency, a user or a role may approve. When any limit exists for a document
/// type in a company, approvers of that type need a limit at least the document's value. A user's own limit
/// takes precedence over the limits of their roles; without one, the highest limit among their roles applies.
/// </summary>
public sealed class ApprovalLimit : ITenantOwned
{
    private ApprovalLimit() { }

    public static ApprovalLimit Create(Guid companyId, string userId, ApprovalDocumentType documentType, decimal maxAmount) =>
        New(companyId, Guard.Required(userId, "User", 100), null, documentType, maxAmount);

    /// <summary>A limit for everyone who holds a role, as named in the identity provider's roles claim.</summary>
    public static ApprovalLimit CreateForRole(Guid companyId, string role, ApprovalDocumentType documentType, decimal maxAmount) =>
        New(companyId, null, Guard.Required(role, "Role", 100), documentType, maxAmount);

    private static ApprovalLimit New(Guid companyId, string? userId, string? role, ApprovalDocumentType documentType, decimal maxAmount)
    {
        if (maxAmount < 0)
            throw new DomainException("validation", "An approval limit cannot be negative.");
        return new ApprovalLimit
        {
            Id = Guid.NewGuid(),
            CompanyId = companyId,
            UserId = userId,
            Role = role,
            DocumentType = documentType,
            MaxAmount = maxAmount,
        };
    }

    public Guid Id { get; private set; }
    public Guid TenantId { get; set; }
    public Guid CompanyId { get; private set; }
    /// <summary>The user the limit is for; null for a role's limit.</summary>
    public string? UserId { get; private set; }

    /// <summary>The role the limit is for; null for a user's limit.</summary>
    public string? Role { get; private set; }
    public ApprovalDocumentType DocumentType { get; private set; }
    public decimal MaxAmount { get; private set; }

    public void Change(decimal maxAmount)
    {
        if (maxAmount < 0)
            throw new DomainException("validation", "An approval limit cannot be negative.");
        MaxAmount = maxAmount;
    }
}
