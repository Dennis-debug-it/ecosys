using Ecosys.Finance.Domain.Messaging;
using Ecosys.Finance.Domain.Setup;
using Ecosys.Finance.Domain.Trade;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Ecosys.Finance.Infrastructure.Persistence.Configurations;

internal sealed class EmailMessageConfiguration : IEntityTypeConfiguration<EmailMessage>
{
    public void Configure(EntityTypeBuilder<EmailMessage> b)
    {
        b.Property(x => x.To).HasMaxLength(200);
        b.Property(x => x.Subject).HasMaxLength(300);
        b.Property(x => x.Body).HasMaxLength(20_000);
        b.Property(x => x.Category).HasMaxLength(30);
        b.Property(x => x.Status).HasConversion<string>().HasMaxLength(20);
        b.Property(x => x.LastError).HasMaxLength(1000);
        b.Property(x => x.CreatedBy).HasMaxLength(100);
        b.Property(x => x.Attachments).AsJson();
        b.Property(x => x.Version).IsRowVersion();
        b.HasIndex(x => new { x.Status, x.NextAttemptAt });
        b.HasIndex(x => new { x.TenantId, x.CompanyId, x.CreatedAt });
        b.HasIndex(x => new { x.TenantId, x.RelatedId });
        b.HasOne<Company>().WithMany().HasForeignKey(x => x.CompanyId).OnDelete(DeleteBehavior.Restrict);
    }
}

internal sealed class NotificationConfiguration : IEntityTypeConfiguration<Notification>
{
    public void Configure(EntityTypeBuilder<Notification> b)
    {
        b.Property(x => x.Audience).HasMaxLength(100);
        b.Property(x => x.Recipient).HasMaxLength(100);
        b.Property(x => x.Category).HasMaxLength(30);
        b.Property(x => x.Title).HasMaxLength(200);
        b.Property(x => x.Body).HasMaxLength(1000);
        b.Property(x => x.Link).HasMaxLength(300);
        b.HasIndex(x => new { x.TenantId, x.Recipient, x.CreatedAt });
        b.HasIndex(x => new { x.TenantId, x.Audience, x.CreatedAt });
        b.HasOne<Company>().WithMany().HasForeignKey(x => x.CompanyId).OnDelete(DeleteBehavior.Restrict);
    }
}

internal sealed class NotificationReadConfiguration : IEntityTypeConfiguration<NotificationRead>
{
    public void Configure(EntityTypeBuilder<NotificationRead> b)
    {
        b.HasKey(x => new { x.NotificationId, x.UserId });
        b.Property(x => x.UserId).HasMaxLength(100);
        b.HasIndex(x => new { x.TenantId, x.UserId });
        b.HasOne<Notification>().WithMany().HasForeignKey(x => x.NotificationId).OnDelete(DeleteBehavior.Cascade);
    }
}

internal sealed class RecurringInvoiceConfiguration : IEntityTypeConfiguration<RecurringInvoice>
{
    public void Configure(EntityTypeBuilder<RecurringInvoice> b)
    {
        b.Property(x => x.Name).HasMaxLength(100);
        b.Property(x => x.Reference).HasMaxLength(100);
        b.Property(x => x.Description).HasMaxLength(500);
        b.Property(x => x.Frequency).HasConversion<string>().HasMaxLength(20);
        b.Property(x => x.Status).HasConversion<string>().HasMaxLength(20);
        b.Property(x => x.CreatedBy).HasMaxLength(100);
        b.Property(x => x.LastError).HasMaxLength(1000);
        b.Property(x => x.Lines).AsJson();
        b.Property(x => x.Version).IsRowVersion();
        b.HasIndex(x => new { x.TenantId, x.CompanyId, x.Name }).IsUnique();
        b.HasIndex(x => new { x.Status, x.NextRunDate });
        b.HasOne<Company>().WithMany().HasForeignKey(x => x.CompanyId).OnDelete(DeleteBehavior.Restrict);
        b.HasOne<Party>().WithMany().HasForeignKey(x => x.CustomerId).OnDelete(DeleteBehavior.Restrict);
    }
}

internal sealed class RecurringInvoiceRunConfiguration : IEntityTypeConfiguration<RecurringInvoiceRun>
{
    public void Configure(EntityTypeBuilder<RecurringInvoiceRun> b)
    {
        // One invoice per occurrence, whatever happens.
        b.HasKey(x => new { x.TemplateId, x.Occurrence });
        b.HasIndex(x => x.DocumentId).IsUnique();
        b.HasOne<RecurringInvoice>().WithMany().HasForeignKey(x => x.TemplateId).OnDelete(DeleteBehavior.Restrict);
        b.HasOne<TradeDocument>().WithMany().HasForeignKey(x => x.DocumentId).OnDelete(DeleteBehavior.Restrict);
    }
}

internal sealed class ReminderSettingsConfiguration : IEntityTypeConfiguration<ReminderSettings>
{
    public void Configure(EntityTypeBuilder<ReminderSettings> b)
    {
        b.Property(x => x.Stages).AsJson();
        b.Property(x => x.ExcludedCustomerIds).AsJson();
        b.Property(x => x.MinimumAmount).HasPrecision(19, 4);
        b.Property(x => x.PaymentInstructions).HasMaxLength(1000);
        b.HasIndex(x => new { x.TenantId, x.CompanyId }).IsUnique();
        b.HasOne<Company>().WithMany().HasForeignKey(x => x.CompanyId).OnDelete(DeleteBehavior.Restrict);
    }
}

internal sealed class ReminderLogConfiguration : IEntityTypeConfiguration<ReminderLog>
{
    public void Configure(EntityTypeBuilder<ReminderLog> b)
    {
        b.HasIndex(x => new { x.DocumentId, x.Stage }).IsUnique();
        b.HasIndex(x => new { x.TenantId, x.CompanyId, x.SentOn });
        b.HasOne<TradeDocument>().WithMany().HasForeignKey(x => x.DocumentId).OnDelete(DeleteBehavior.Restrict);
        b.HasOne<EmailMessage>().WithMany().HasForeignKey(x => x.EmailId).OnDelete(DeleteBehavior.Restrict);
    }
}
