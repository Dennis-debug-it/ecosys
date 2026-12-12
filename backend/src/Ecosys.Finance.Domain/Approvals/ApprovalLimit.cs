using Ecosys.Finance.Domain.Common;

namespace Ecosys.Finance.Domain.Approvals;

public enum ApprovalDocumentType
{
    ManualJournal,
    SupplierBill,
    SupplierPayment,
}

/// <summary>
/// The largest document, in base currency, a user may approve. When any limit exists for a document
/// type in a company, approvers of that type need a limit at least the document's value.
/// </summary>
public sealed class ApprovalLimit : ITenantOwned
{
    private ApprovalLimit() { }

    public static ApprovalLimit Create(Guid companyId, string userId, ApprovalDocumentType documentType, decimal maxAmount)
    {
        if (maxAmount < 0)
            throw new DomainException("validation", "An approval limit cannot be negative.");
        return new ApprovalLimit
        {
            Id = Guid.NewGuid(),
            CompanyId = companyId,
            UserId = Guard.Required(userId, "User", 100),
            DocumentType = documentType,
            MaxAmount = maxAmount,
        };
    }

    public Guid Id { get; private set; }
    public Guid TenantId { get; set; }
    public Guid CompanyId { get; private set; }
    public string UserId { get; private set; } = null!;
    public ApprovalDocumentType DocumentType { get; private set; }
    public decimal MaxAmount { get; private set; }

    public void Change(decimal maxAmount)
    {
        if (maxAmount < 0)
            throw new DomainException("validation", "An approval limit cannot be negative.");
        MaxAmount = maxAmount;
    }
}
