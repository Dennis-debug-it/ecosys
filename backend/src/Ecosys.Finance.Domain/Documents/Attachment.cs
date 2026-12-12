using Ecosys.Finance.Domain.Common;

namespace Ecosys.Finance.Domain.Documents;

/// <summary>
/// A supporting document (a supplier's invoice scan, a receipt photo, a contract) attached to a record. Removing one hides
/// it but keeps the file: Kenyan tax law requires books and their source documents to be kept for five years, and the audit
/// trail must still show what the record was approved on. Once the retention period has passed, the file of a removed
/// attachment is deleted; the record (name, size, SHA-256, who removed it and why) stays.
/// </summary>
public sealed class Attachment : ITenantOwned
{
    public const long MaxBytes = 10 * 1024 * 1024;
    public const int MaxPerRecord = 50;

    private Attachment() { }

    public static Attachment Create(Guid companyId, string entityType, Guid entityId, string fileName, string contentType, long size,
        string sha256, Guid storageId, string userId, DateTimeOffset now)
    {
        if (!AttachmentTargets.All.Contains(entityType))
            throw new DomainException("validation", $"Files cannot be attached to '{entityType}'.");
        if (size <= 0) throw new DomainException("validation", "The file is empty.");
        if (size > MaxBytes) throw new DomainException("file_too_large", "Files may be at most 10 MB.");
        return new Attachment
        {
            Id = Guid.NewGuid(),
            CompanyId = companyId,
            EntityType = entityType,
            EntityId = entityId,
            FileName = SafeFileName(fileName),
            ContentType = contentType,
            Size = size,
            Sha256 = sha256,
            StorageId = storageId,
            UploadedBy = userId,
            UploadedAt = now,
        };
    }

    public Guid Id { get; private set; }
    public Guid TenantId { get; set; }
    public Guid CompanyId { get; private set; }
    public string EntityType { get; private set; } = null!;
    public Guid EntityId { get; private set; }
    public string FileName { get; private set; } = null!;

    /// <summary>Detected from the file's contents, never taken from the upload.</summary>
    public string ContentType { get; private set; } = null!;

    public long Size { get; private set; }

    /// <summary>Hex SHA-256 of the content, for integrity checks and to spot the same file attached twice.</summary>
    public string Sha256 { get; private set; } = null!;

    /// <summary>Where the content lives in the file store; null once the file is purged.</summary>
    public Guid? StorageId { get; private set; }

    public string UploadedBy { get; private set; } = null!;
    public DateTimeOffset UploadedAt { get; private set; }
    public string? RemovedBy { get; private set; }
    public DateTimeOffset? RemovedAt { get; private set; }
    public string? RemovalReason { get; private set; }
    public bool IsRemoved => RemovedAt is not null;

    /// <summary>When the file was deleted after the retention period. The record stays as evidence it existed.</summary>
    public DateTimeOffset? PurgedAt { get; private set; }

    public bool IsPurged => PurgedAt is not null;

    /// <summary>The earliest time the file may be deleted: the end of the calendar year of upload plus the retention period.</summary>
    public static DateTimeOffset RetainUntil(DateTimeOffset uploadedAt, int retentionYears) =>
        new(uploadedAt.UtcDateTime.Year + retentionYears, 12, 31, 23, 59, 59, TimeSpan.Zero);

    /// <summary>
    /// Marks the file deleted and returns where its bytes are, for the caller to delete in the same unit of work.
    /// Only a removed attachment past retention, and past the grace period after removal, is purged.
    /// </summary>
    public Guid Purge(int retentionYears, TimeSpan grace, DateTimeOffset now)
    {
        if (!IsRemoved) throw new DomainException("attachment_live", "Only a removed attachment can be purged.");
        if (IsPurged) throw new ConflictException("already_purged", "This attachment's file was already deleted.");
        if (now < RetainUntil(UploadedAt, retentionYears) || now < RemovedAt!.Value + grace)
            throw new DomainException("retention", $"This file must be kept until {RetainUntil(UploadedAt, retentionYears):d MMM yyyy}.");
        var storage = StorageId!.Value;
        StorageId = null;
        PurgedAt = now;
        return storage;
    }

    public void Remove(string userId, string reason, DateTimeOffset now)
    {
        if (IsRemoved) throw new ConflictException("already_removed", "This attachment was already removed.");
        RemovalReason = Guard.Required(reason, "Reason", 500);
        RemovedBy = userId;
        RemovedAt = now;
    }

    /// <summary>Keeps the name only: no path, no control characters, at most 200 characters.</summary>
    public static string SafeFileName(string name)
    {
        var bare = Path.GetFileName((name ?? "").Replace('\\', '/'));
        var clean = new string(bare.Where(c => !char.IsControl(c) && c is not ('"' or '<' or '>' or '|' or ':' or '*' or '?')).ToArray()).Trim();
        if (clean.Length == 0) clean = "file";
        if (clean.Length > 200)
        {
            var ext = Path.GetExtension(clean);
            clean = clean[..(200 - ext.Length)] + ext;
        }
        return clean;
    }
}

/// <summary>The records files can be attached to, as they appear in the API path.</summary>
public static class AttachmentTargets
{
    public const string Journal = "journals";
    public const string TradeDocument = "documents";
    public const string Settlement = "settlements";
    public const string CashbookEntry = "cashbook-entries";
    public const string Party = "parties";
    public const string BankReconciliation = "bank-reconciliations";
    public const string FixedAsset = "fixed-assets";
    public const string ExpenseClaim = "expense-claims";
    public const string Budget = "budgets";

    public static readonly IReadOnlySet<string> All = new HashSet<string>
    {
        Journal, TradeDocument, Settlement, CashbookEntry, Party, BankReconciliation, FixedAsset, ExpenseClaim, Budget,
    };
}

/// <summary>The bytes of a stored file, in the database file store.</summary>
public sealed class StoredFile : ITenantOwned
{
    private StoredFile() { }

    public StoredFile(Guid id, byte[] content)
    {
        Id = id;
        Content = content;
    }

    public Guid Id { get; private set; }
    public Guid TenantId { get; set; }
    public byte[] Content { get; private set; } = null!;
}
