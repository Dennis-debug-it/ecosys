using Ecosys.Finance.Domain.Common;

namespace Ecosys.Finance.Domain.Assets;

/// <summary>
/// Maintenance cost of an asset, posted from CMMS. The journal carries the money; this links it to the asset, so the register
/// can show each asset's running cost beside its depreciation (cost of ownership). Maintenance is expensed: improvements that
/// add to an asset's cost go through the asset register, not CMMS.
/// </summary>
public sealed class AssetMaintenance : ITenantOwned
{
    private AssetMaintenance() { }

    public AssetMaintenance(Guid companyId, Guid assetId, Guid journalId, DateOnly date, decimal amount, string source, string reference,
        string? workOrder, DateTimeOffset now)
    {
        if (amount <= 0) throw new DomainException("validation", "The maintenance cost must be above zero.");
        Id = Guid.NewGuid();
        CompanyId = companyId;
        AssetId = assetId;
        JournalId = journalId;
        Date = date;
        Amount = amount;
        Source = Guard.Required(source, "Source", 50);
        Reference = Guard.Required(reference, "Reference", 100);
        WorkOrder = Guard.Optional(workOrder, "Work order", 60);
        CreatedAt = now;
    }

    public Guid Id { get; private set; }
    public Guid TenantId { get; set; }
    public Guid CompanyId { get; private set; }
    public Guid AssetId { get; private set; }
    public Guid JournalId { get; private set; }
    public DateOnly Date { get; private set; }

    /// <summary>In base currency.</summary>
    public decimal Amount { get; private set; }

    public string Source { get; private set; } = null!;
    public string Reference { get; private set; } = null!;
    public string? WorkOrder { get; private set; }
    public DateTimeOffset CreatedAt { get; private set; }
}
