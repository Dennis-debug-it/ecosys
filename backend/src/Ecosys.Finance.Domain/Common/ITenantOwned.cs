namespace Ecosys.Finance.Domain.Common;

/// <summary>
/// Every tenant-owned row carries its tenant. The persistence layer stamps it on insert
/// and filters every query by the current tenant.
/// </summary>
public interface ITenantOwned
{
    Guid TenantId { get; set; }
}
