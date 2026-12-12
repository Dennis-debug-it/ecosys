using Ecosys.Finance.Domain.Approvals;
using Ecosys.Finance.Domain.Setup;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Ecosys.Finance.Infrastructure.Persistence.Configurations;

internal sealed class ApprovalDelegationConfiguration : IEntityTypeConfiguration<ApprovalDelegation>
{
    public void Configure(EntityTypeBuilder<ApprovalDelegation> b)
    {
        b.Property(x => x.DelegatorId).HasMaxLength(100);
        b.Property(x => x.DelegateId).HasMaxLength(100);
        b.Property(x => x.Reason).HasMaxLength(500);
        b.Property(x => x.CreatedBy).HasMaxLength(100);
        b.Property(x => x.RevokedBy).HasMaxLength(100);
        b.Property(x => x.DocumentTypes).AsJson();
        b.HasIndex(x => new { x.TenantId, x.CompanyId, x.DelegateId, x.EndsOn });
        b.HasOne<Company>().WithMany().HasForeignKey(x => x.CompanyId).OnDelete(DeleteBehavior.Restrict);
        b.ToTable(t => t.HasCheckConstraint("ck_approval_delegations_dates", "ends_on >= starts_on AND lower(delegator_id) <> lower(delegate_id)"));
    }
}

internal sealed class DelegatedApprovalConfiguration : IEntityTypeConfiguration<DelegatedApproval>
{
    public void Configure(EntityTypeBuilder<DelegatedApproval> b)
    {
        b.Property(x => x.DocumentType).HasConversion<string>().HasMaxLength(30);
        b.Property(x => x.ApprovedBy).HasMaxLength(100);
        b.Property(x => x.OnBehalfOf).HasMaxLength(100);
        b.HasIndex(x => new { x.TenantId, x.CompanyId, x.DelegationId });
        b.HasOne<ApprovalDelegation>().WithMany().HasForeignKey(x => x.DelegationId).OnDelete(DeleteBehavior.Restrict);
    }
}
