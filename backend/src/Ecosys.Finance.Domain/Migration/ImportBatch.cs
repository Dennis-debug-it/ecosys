using Ecosys.Finance.Domain.Common;

namespace Ecosys.Finance.Domain.Migration;

/// <summary>What a migration file holds. Import in this order: accounts, parties, open items, then the opening balances.</summary>
public enum ImportKind
{
    Accounts,
    Customers,
    Suppliers,
    OpenReceivables,
    OpenPayables,
    OpeningBalances,

    /// <summary>Monthly net movements per account for months before go-live, for comparatives and trends.</summary>
    MonthlyHistory,
}

public enum ImportStatus
{
    /// <summary>Every row passed a full dry run. Ready to commit.</summary>
    Validated,

    /// <summary>The dry run found errors. Fix the file and upload it again.</summary>
    Invalid,

    Committed,
    Discarded,
}

/// <summary>
/// A data migration file, staged: uploaded, validated by a dry run that applies every row and rolls back,
/// previewed, then committed in one transaction. Nothing is written until the whole file is valid.
/// </summary>
public sealed class ImportBatch : ITenantOwned
{
    public const int MaxRows = 20_000;
    public const int MaxBytes = 5 * 1024 * 1024;
    public const int MaxErrors = 100;

    private ImportBatch() { }

    public static ImportBatch Create(Guid companyId, ImportKind kind, string fileName, string content, DateOnly? openingDate,
        string userId, DateTimeOffset now)
    {
        if (kind.NeedsOpeningDate() && openingDate is null)
            throw new DomainException("validation", "An opening date is required for open items and opening balances.");
        if (string.IsNullOrWhiteSpace(content))
            throw new DomainException("validation", "The file is empty.");
        if (content.Length > MaxBytes)
            throw new DomainException("validation", "A migration file can be at most 5 MB. Split it into several files.");

        return new ImportBatch
        {
            Id = Guid.NewGuid(),
            CompanyId = companyId,
            Kind = kind,
            Status = ImportStatus.Invalid,
            FileName = Guard.Required(fileName, "File name", 200),
            Content = content,
            OpeningDate = kind.NeedsOpeningDate() ? openingDate : null,
            CreatedBy = Guard.Required(userId, "User", 100),
            CreatedAt = now,
        };
    }

    public Guid Id { get; private set; }
    public Guid TenantId { get; set; }
    public Guid CompanyId { get; private set; }
    public ImportKind Kind { get; private set; }
    public ImportStatus Status { get; private set; }
    public string FileName { get; private set; } = null!;

    /// <summary>The uploaded CSV, kept so the commit applies exactly what was validated and as an audit record.</summary>
    public string Content { get; private set; } = null!;

    /// <summary>The ledger date of open items and opening balances: the day the old system's balances are taken from.</summary>
    public DateOnly? OpeningDate { get; private set; }

    public int RowCount { get; private set; }
    public List<string> Errors { get; private set; } = [];

    /// <summary>What the commit will do: counts and totals.</summary>
    public List<string> Summary { get; private set; } = [];

    public string CreatedBy { get; private set; } = null!;
    public DateTimeOffset CreatedAt { get; private set; }
    public DateTimeOffset? ValidatedAt { get; private set; }
    public string? CommittedBy { get; private set; }
    public DateTimeOffset? CommittedAt { get; private set; }
    public string? DiscardedBy { get; private set; }
    public DateTimeOffset? DiscardedAt { get; private set; }

    /// <summary>Optimistic concurrency token (PostgreSQL xmin).</summary>
    public uint Version { get; private set; }

    public void RecordValidation(int rowCount, IReadOnlyList<string> errors, IReadOnlyList<string> summary, DateTimeOffset now)
    {
        if (Status is ImportStatus.Committed or ImportStatus.Discarded)
            throw new ConflictException("import_closed", $"This import is already {Status.ToString().ToLowerInvariant()}.");
        RowCount = rowCount;
        Errors = errors.Take(MaxErrors).ToList();
        Summary = summary.ToList();
        Status = errors.Count == 0 ? ImportStatus.Validated : ImportStatus.Invalid;
        ValidatedAt = now;
    }

    public void EnsureCanCommit()
    {
        if (Status != ImportStatus.Validated)
            throw new ConflictException("import_not_validated",
                Status == ImportStatus.Invalid ? "The file has errors. Fix them and upload it again." : $"This import is already {Status.ToString().ToLowerInvariant()}.");
    }

    public void MarkCommitted(string userId, DateTimeOffset now)
    {
        EnsureCanCommit();
        Status = ImportStatus.Committed;
        CommittedBy = Guard.Required(userId, "User", 100);
        CommittedAt = now;
    }

    public void Discard(string userId, DateTimeOffset now)
    {
        if (Status is ImportStatus.Committed or ImportStatus.Discarded)
            throw new ConflictException("import_closed", $"This import is already {Status.ToString().ToLowerInvariant()}.");
        Status = ImportStatus.Discarded;
        DiscardedBy = Guard.Required(userId, "User", 100);
        DiscardedAt = now;
    }
}

public static class ImportKindExtensions
{
    public static bool NeedsOpeningDate(this ImportKind kind) =>
        kind is ImportKind.OpenReceivables or ImportKind.OpenPayables or ImportKind.OpeningBalances;
}
