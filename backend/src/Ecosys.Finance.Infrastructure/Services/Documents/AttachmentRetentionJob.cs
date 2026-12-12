using Ecosys.Finance.Infrastructure.Persistence;
using Ecosys.Finance.Infrastructure.Services.Privacy;
using Ecosys.Finance.Infrastructure.Services.Scheduling;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace Ecosys.Finance.Infrastructure.Services.Documents;

/// <summary>
/// Deletes the files of removed attachments once they are past the retention period (the end of the calendar year of upload
/// plus <see cref="PrivacyOptions.RetentionYears"/>) and the grace period after removal. Live attachments are never purged:
/// they are the source documents of the books. The attachment record stays, with its SHA-256, as evidence the file existed.
/// </summary>
public sealed class AttachmentRetentionJob(
    FinanceDbContext db,
    IFileStore store,
    IOptions<PrivacyOptions> options,
    TimeProvider clock,
    ILogger<AttachmentRetentionJob> logger) : IScheduledJob
{
    /// <summary>Files purged per run, so one tenant's backlog does not hold up the scheduler.</summary>
    public const int BatchSize = 200;

    public string Name => "attachment-retention";

    public async Task RunAsync(CancellationToken ct) => await PurgeDueAsync(clock.GetUtcNow(), ct);

    /// <summary>Purges what is due at the given time. Returns how many files were deleted.</summary>
    public async Task<int> PurgeDueAsync(DateTimeOffset now, CancellationToken ct)
    {
        var years = options.Value.RetentionYears;
        var grace = TimeSpan.FromDays(options.Value.AttachmentPurgeGraceDays);
        // Retention ends on 31 December of (year of upload + years), so anything uploaded before 1 January of (this year - years)
        // is past it. The domain checks each one exactly.
        var uploadedBefore = new DateTimeOffset(now.UtcDateTime.Year - years, 1, 1, 0, 0, 0, TimeSpan.Zero);
        var removedBefore = (now - grace).ToUniversalTime();

        // Rows another instance is purging are skipped, so several API instances can run the job at once.
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        var due = await db.Attachments
            .FromSql($"""
                SELECT * FROM attachments
                WHERE removed_at IS NOT NULL AND purged_at IS NULL AND removed_at <= {removedBefore} AND uploaded_at < {uploadedBefore}
                ORDER BY uploaded_at
                LIMIT {BatchSize}
                FOR UPDATE SKIP LOCKED
                """)
            .ToListAsync(ct);
        if (due.Count == 0) return 0;

        foreach (var attachment in due)
            await store.DeleteAsync(attachment.Purge(years, grace, now), ct);
        await db.SaveChangesAsync(ct);
        await transaction.CommitAsync(ct);
        logger.LogInformation("Deleted the files of {Count} removed attachments past retention.", due.Count);
        return due.Count;
    }
}
