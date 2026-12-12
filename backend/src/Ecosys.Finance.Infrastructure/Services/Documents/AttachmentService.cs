using System.Security.Cryptography;
using Ecosys.Finance.Domain.Common;
using Ecosys.Finance.Domain.Documents;
using Ecosys.Finance.Infrastructure.Persistence;
using Ecosys.Finance.Infrastructure.Tenancy;
using Microsoft.EntityFrameworkCore;

namespace Ecosys.Finance.Infrastructure.Services.Documents;

public sealed record AttachmentContent(Attachment Attachment, byte[] Content);

public sealed class AttachmentService(
    FinanceDbContext db,
    CompanyContext companies,
    IFileStore store,
    ICurrentUser user,
    TimeProvider clock)
{
    public async Task<List<Attachment>> ListAsync(Guid companyId, string entityType, Guid entityId, bool includeRemoved, CancellationToken ct)
    {
        await EnsureTargetAsync(companyId, entityType, entityId, ct);
        var query = db.Attachments.AsNoTracking().Where(a => a.CompanyId == companyId && a.EntityType == entityType && a.EntityId == entityId);
        if (!includeRemoved) query = query.Where(a => a.RemovedAt == null);
        return await query.OrderBy(a => a.UploadedAt).ToListAsync(ct);
    }

    public async Task<Attachment> UploadAsync(Guid companyId, string entityType, Guid entityId, string fileName, byte[] content, CancellationToken ct)
    {
        await EnsureTargetAsync(companyId, entityType, entityId, ct);
        if (content.LongLength > Attachment.MaxBytes) throw new DomainException("file_too_large", "Files may be at most 10 MB.");
        var contentType = FileSniffer.Detect(content, fileName)
            ?? throw new DomainException("unsupported_file", "Attach a PDF, an image (PNG, JPEG, WebP, HEIC), an Excel or Word file, or a CSV or text file.");
        var count = await db.Attachments.CountAsync(a => a.CompanyId == companyId && a.EntityType == entityType && a.EntityId == entityId && a.RemovedAt == null, ct);
        if (count >= Attachment.MaxPerRecord)
            throw new DomainException("too_many_attachments", $"A record can have at most {Attachment.MaxPerRecord} attachments.");

        var storageId = await store.SaveAsync(content, ct);
        var attachment = Attachment.Create(companyId, entityType, entityId, fileName, contentType, content.LongLength,
            Convert.ToHexStringLower(SHA256.HashData(content)), storageId, user.UserId, clock.GetUtcNow());
        db.Attachments.Add(attachment);
        await db.SaveChangesAsync(ct);
        return attachment;
    }

    public async Task<AttachmentContent> DownloadAsync(Guid companyId, Guid attachmentId, CancellationToken ct)
    {
        var attachment = await db.Attachments.AsNoTracking().SingleOrDefaultAsync(a => a.Id == attachmentId && a.CompanyId == companyId, ct)
            ?? throw new NotFoundException("Attachment", attachmentId);
        if (attachment.PurgedAt is { } purged)
            throw new DomainException("attachment_purged", $"This file was deleted on {purged:d MMM yyyy}, after the retention period. Its record is kept.");
        var content = await store.ReadAsync(attachment.StorageId!.Value, ct);
        if (!Convert.ToHexStringLower(SHA256.HashData(content)).Equals(attachment.Sha256, StringComparison.Ordinal))
            throw new InvalidOperationException($"Attachment {attachmentId} failed its integrity check.");
        return new AttachmentContent(attachment, content);
    }

    public async Task<Attachment> RemoveAsync(Guid companyId, Guid attachmentId, string reason, CancellationToken ct)
    {
        var attachment = await db.Attachments.SingleOrDefaultAsync(a => a.Id == attachmentId && a.CompanyId == companyId, ct)
            ?? throw new NotFoundException("Attachment", attachmentId);
        attachment.Remove(user.UserId, reason, clock.GetUtcNow());
        await db.SaveChangesAsync(ct);
        return attachment;
    }

    /// <summary>Counts of live attachments per record, for list screens.</summary>
    public async Task<Dictionary<Guid, int>> CountsAsync(Guid companyId, string entityType, IReadOnlyCollection<Guid> ids, CancellationToken ct) =>
        await db.Attachments.AsNoTracking()
            .Where(a => a.CompanyId == companyId && a.EntityType == entityType && ids.Contains(a.EntityId) && a.RemovedAt == null)
            .GroupBy(a => a.EntityId).Select(g => new { g.Key, Count = g.Count() })
            .ToDictionaryAsync(x => x.Key, x => x.Count, ct);

    private async Task EnsureTargetAsync(Guid companyId, string entityType, Guid entityId, CancellationToken ct)
    {
        await companies.EnsureExistsAsync(companyId, ct);
        var exists = entityType switch
        {
            AttachmentTargets.Journal => await db.JournalEntries.AnyAsync(x => x.Id == entityId && x.CompanyId == companyId, ct),
            AttachmentTargets.TradeDocument => await db.TradeDocuments.AnyAsync(x => x.Id == entityId && x.CompanyId == companyId, ct),
            AttachmentTargets.Settlement => await db.Settlements.AnyAsync(x => x.Id == entityId && x.CompanyId == companyId, ct),
            AttachmentTargets.CashbookEntry => await db.CashbookEntries.AnyAsync(x => x.Id == entityId && x.CompanyId == companyId, ct),
            AttachmentTargets.Party => await db.Parties.AnyAsync(x => x.Id == entityId && x.CompanyId == companyId, ct),
            AttachmentTargets.BankReconciliation => await db.BankReconciliations.AnyAsync(x => x.Id == entityId && x.CompanyId == companyId, ct),
            _ when AttachmentTargets.All.Contains(entityType) => await TargetExtensionsAsync(companyId, entityType, entityId, ct),
            _ => throw new NotFoundException("Record type", entityType),
        };
        if (!exists) throw new NotFoundException(entityType, entityId);
    }

    private async Task<bool> TargetExtensionsAsync(Guid companyId, string entityType, Guid entityId, CancellationToken ct) => entityType switch
    {
        AttachmentTargets.FixedAsset => await db.FixedAssets.AnyAsync(x => x.Id == entityId && x.CompanyId == companyId, ct),
        // Receipts on a claim: the claimant's own, or any for those who review claims (checked by the controller).
        AttachmentTargets.ExpenseClaim => await db.ExpenseClaims.AnyAsync(x => x.Id == entityId && x.CompanyId == companyId, ct),
        AttachmentTargets.Budget => await db.Budgets.AnyAsync(x => x.Id == entityId && x.CompanyId == companyId, ct),
        _ => throw new NotFoundException("Record type", entityType),
    };
}
