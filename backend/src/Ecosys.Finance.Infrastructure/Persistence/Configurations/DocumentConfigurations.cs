using Ecosys.Finance.Domain.Documents;
using Ecosys.Finance.Domain.Setup;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Ecosys.Finance.Infrastructure.Persistence.Configurations;

internal sealed class AttachmentConfiguration : IEntityTypeConfiguration<Attachment>
{
    public void Configure(EntityTypeBuilder<Attachment> b)
    {
        b.Property(x => x.EntityType).HasMaxLength(40);
        b.Property(x => x.FileName).HasMaxLength(200);
        b.Property(x => x.ContentType).HasMaxLength(100);
        b.Property(x => x.Sha256).HasMaxLength(64).IsFixedLength();
        b.Property(x => x.UploadedBy).HasMaxLength(100);
        b.Property(x => x.RemovedBy).HasMaxLength(100);
        b.Property(x => x.RemovalReason).HasMaxLength(500);
        b.HasIndex(x => new { x.TenantId, x.CompanyId, x.EntityType, x.EntityId });
        b.HasIndex(x => x.StorageId).IsUnique();
        b.HasOne<Company>().WithMany().HasForeignKey(x => x.CompanyId).OnDelete(DeleteBehavior.Restrict);
        b.HasOne<StoredFile>().WithMany().HasForeignKey(x => x.StorageId).OnDelete(DeleteBehavior.Restrict);
        b.ToTable(t =>
        {
            t.HasCheckConstraint("ck_attachments_size", "size > 0 AND size <= 10485760");
            // The file is gone only when purged, and only a removed attachment is purged.
            t.HasCheckConstraint("ck_attachments_purged", "(storage_id IS NULL) = (purged_at IS NOT NULL) AND (purged_at IS NULL OR removed_at IS NOT NULL)");
        });
    }
}

internal sealed class StoredFileConfiguration : IEntityTypeConfiguration<StoredFile>
{
    public void Configure(EntityTypeBuilder<StoredFile> b)
    {
        b.Property(x => x.Id).ValueGeneratedNever();
    }
}
