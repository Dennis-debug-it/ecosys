using Ecosys.Finance.Domain.Common;
using Ecosys.Finance.Domain.Documents;
using static Ecosys.Finance.Domain.Tests.TestData;

namespace Ecosys.Finance.Domain.Tests;

public class AttachmentTests
{
    private static readonly DateTimeOffset Uploaded = new(2026, 3, 10, 9, 0, 0, TimeSpan.Zero);
    private static readonly TimeSpan Grace = TimeSpan.FromDays(90);

    private static Attachment Lease() =>
        Attachment.Create(CompanyId, AttachmentTargets.Journal, Guid.NewGuid(), "lease.pdf", "application/pdf", 10, new string('a', 64), Guid.NewGuid(), "maker", Uploaded);

    [Fact]
    public void Retention_runs_to_the_end_of_the_year_of_upload_plus_the_retention_period() =>
        Assert.Equal(new DateTimeOffset(2033, 12, 31, 23, 59, 59, TimeSpan.Zero), Attachment.RetainUntil(Uploaded, 7));

    [Fact]
    public void Only_a_removed_attachment_past_retention_and_grace_is_purged()
    {
        var attachment = Lease();
        var late = new DateTimeOffset(2034, 6, 1, 0, 0, 0, TimeSpan.Zero);
        Assert.Equal("attachment_live", Assert.ThrowsAny<DomainException>(() => attachment.Purge(7, Grace, late)).Code);

        // Removed a month before the purge would run: the grace period keeps it.
        attachment.Remove("maker", "Duplicate", late.AddDays(-30));
        Assert.Equal("retention", Assert.ThrowsAny<DomainException>(() => attachment.Purge(7, Grace, late)).Code);
        Assert.Equal("retention", Assert.ThrowsAny<DomainException>(() => attachment.Purge(8, Grace, late.AddDays(90))).Code);

        var storage = attachment.StorageId;
        Assert.Equal(storage, attachment.Purge(7, Grace, late.AddDays(90)));
        Assert.Null(attachment.StorageId);
        Assert.True(attachment.IsPurged);
        Assert.Equal("already_purged", Assert.ThrowsAny<DomainException>(() => attachment.Purge(7, Grace, late.AddDays(91))).Code);
    }
}
