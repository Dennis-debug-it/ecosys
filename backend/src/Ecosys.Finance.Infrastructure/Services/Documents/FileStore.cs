using Ecosys.Finance.Domain.Documents;
using Ecosys.Finance.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace Ecosys.Finance.Infrastructure.Services.Documents;

/// <summary>
/// Where attachment bytes live. The default keeps them in PostgreSQL, under the same row-level security and backups as
/// the books; an object store (S3-compatible, Azure Blob) can replace it without changing the attachment records.
/// </summary>
public interface IFileStore
{
    /// <summary>Stages the content as part of the caller's unit of work. Returns its storage id.</summary>
    Task<Guid> SaveAsync(byte[] content, CancellationToken ct);

    Task<byte[]> ReadAsync(Guid storageId, CancellationToken ct);

    /// <summary>Stages the deletion as part of the caller's unit of work. Deleting content that is already gone is not an error.</summary>
    Task DeleteAsync(Guid storageId, CancellationToken ct);
}

public sealed class DatabaseFileStore(FinanceDbContext db) : IFileStore
{
    public Task<Guid> SaveAsync(byte[] content, CancellationToken ct)
    {
        var id = Guid.NewGuid();
        db.StoredFiles.Add(new StoredFile(id, content));
        return Task.FromResult(id);
    }

    public async Task<byte[]> ReadAsync(Guid storageId, CancellationToken ct) =>
        await db.StoredFiles.AsNoTracking().Where(f => f.Id == storageId).Select(f => f.Content).SingleOrDefaultAsync(ct)
        ?? throw new Domain.Common.NotFoundException("File", storageId);

    public async Task DeleteAsync(Guid storageId, CancellationToken ct)
    {
        var file = await db.StoredFiles.FindAsync([storageId], ct);
        if (file is not null) db.StoredFiles.Remove(file);
    }
}

/// <summary>
/// Identifies an upload by its first bytes, not by the name or content type the browser sent, and accepts only formats
/// that cannot run script when opened: PDF, images, Office Open XML and plain text.
/// </summary>
public static class FileSniffer
{
    public static string? Detect(ReadOnlySpan<byte> content, string fileName)
    {
        var ext = Path.GetExtension(fileName).ToLowerInvariant();
        if (content.StartsWith("%PDF-"u8)) return "application/pdf";
        if (content.StartsWith((ReadOnlySpan<byte>)[0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A])) return "image/png";
        if (content.StartsWith((ReadOnlySpan<byte>)[0xFF, 0xD8, 0xFF])) return "image/jpeg";
        if (content.Length > 12 && content.StartsWith("RIFF"u8) && content[8..12].SequenceEqual("WEBP"u8)) return "image/webp";
        if (content.Length > 12 && content[4..12].SequenceEqual("ftypheic"u8)) return "image/heic";
        if (content.StartsWith("PK\x03\x04"u8))
        {
            return ext switch
            {
                ".xlsx" => "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet",
                ".docx" => "application/vnd.openxmlformats-officedocument.wordprocessingml.document",
                _ => null, // Other zip files could carry anything.
            };
        }
        if (ext is ".csv" or ".txt" && IsText(content)) return ext == ".csv" ? "text/csv" : "text/plain";
        return null;
    }

    private static bool IsText(ReadOnlySpan<byte> content)
    {
        if (content.IndexOf((byte)0) >= 0) return false;
        try
        {
            _ = new System.Text.UTF8Encoding(false, true).GetCharCount(content);
            return true;
        }
        catch (System.Text.DecoderFallbackException)
        {
            return false;
        }
    }
}
