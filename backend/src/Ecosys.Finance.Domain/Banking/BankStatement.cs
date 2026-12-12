using Ecosys.Finance.Domain.Common;

namespace Ecosys.Finance.Domain.Banking;

/// <summary>One uploaded statement file. Lines already imported (same content) are skipped, so a file can be uploaded again safely.</summary>
public sealed class BankStatementImport : ITenantOwned
{
    private BankStatementImport() { }

    public static BankStatementImport Create(BankAccount account, string fileName, int imported, int duplicates, string userId, DateTimeOffset now) => new()
    {
        Id = Guid.NewGuid(),
        CompanyId = account.CompanyId,
        BankAccountId = account.Id,
        FileName = Guard.Required(fileName, "File name", 200),
        LineCount = imported,
        DuplicateCount = duplicates,
        ImportedBy = userId,
        ImportedAt = now,
    };

    public Guid Id { get; private set; }
    public Guid TenantId { get; set; }
    public Guid CompanyId { get; private set; }
    public Guid BankAccountId { get; private set; }
    public string FileName { get; private set; } = null!;
    public int LineCount { get; private set; }
    public int DuplicateCount { get; private set; }
    public string ImportedBy { get; private set; } = null!;
    public DateTimeOffset ImportedAt { get; private set; }
}

/// <summary>
/// A line of a bank or M-Pesa statement. Amount is positive for money in and negative for money out, in
/// the account's currency. It is matched to at most one journal line on the account's ledger account.
/// </summary>
public sealed class BankStatementLine : ITenantOwned
{
    private BankStatementLine() { }

    public static BankStatementLine Create(BankAccount account, Guid importId, DateOnly date, string? description, string? reference,
        decimal amount, decimal? balance, string hash)
    {
        if (amount == 0) throw new DomainException("validation", "A statement line needs a non-zero amount.");
        return new BankStatementLine
        {
            Id = Guid.NewGuid(),
            CompanyId = account.CompanyId,
            BankAccountId = account.Id,
            ImportId = importId,
            Date = date,
            Description = Truncate(description, 500),
            Reference = Truncate(reference, 100),
            Amount = amount,
            Balance = balance,
            Hash = hash,
        };
    }

    public Guid Id { get; private set; }
    public Guid TenantId { get; set; }
    public Guid CompanyId { get; private set; }
    public Guid BankAccountId { get; private set; }
    public Guid ImportId { get; private set; }
    public DateOnly Date { get; private set; }
    public string? Description { get; private set; }
    public string? Reference { get; private set; }
    public decimal Amount { get; private set; }
    public decimal? Balance { get; private set; }

    /// <summary>Content fingerprint; unique per account, so re-imports skip lines already loaded.</summary>
    public string Hash { get; private set; } = null!;

    public Guid? MatchedJournalLineId { get; private set; }
    public string? MatchedBy { get; private set; }
    public DateTimeOffset? MatchedAt { get; private set; }
    public Guid? ReconciliationId { get; private set; }

    /// <summary>Set instead of <see cref="MatchedJournalLineId"/> when the line clears an item uncleared at cut-over.</summary>
    public Guid? MatchedOpeningItemId { get; private set; }

    public bool IsMatched => MatchedJournalLineId is not null || MatchedOpeningItemId is not null;

    public void Match(Guid journalLineId, decimal debit, decimal credit, string userId, DateTimeOffset now)
    {
        if (IsMatched) throw new ConflictException("already_matched", "This statement line is already matched.");
        var bookAmount = debit - credit;
        if (bookAmount != Amount)
            throw new DomainException("amount_mismatch", $"The statement shows {Amount}; the ledger line is {bookAmount}.");
        MatchedJournalLineId = journalLineId;
        MatchedBy = userId;
        MatchedAt = now;
    }

    public void MatchOpening(BankOpeningItem item, string userId, DateTimeOffset now)
    {
        if (IsMatched) throw new ConflictException("already_matched", "This statement line is already matched.");
        if (item.BankAccountId != BankAccountId) throw new DomainException("validation", "That opening item belongs to another bank account.");
        if (item.Amount != Amount)
            throw new DomainException("amount_mismatch", $"The statement shows {Amount}; the opening item is {item.Amount}.");
        MatchedOpeningItemId = item.Id;
        MatchedBy = userId;
        MatchedAt = now;
    }

    public void Unmatch(BankAccount account)
    {
        if (!IsMatched) throw new DomainException("not_matched", "This statement line is not matched.");
        account.EnsureNotReconciled(Date);
        MatchedJournalLineId = null;
        MatchedOpeningItemId = null;
        MatchedBy = null;
        MatchedAt = null;
    }

    internal void MarkReconciled(Guid reconciliationId) => ReconciliationId = reconciliationId;

    private static string? Truncate(string? value, int max)
    {
        var trimmed = value?.Trim();
        return string.IsNullOrEmpty(trimmed) ? null : trimmed.Length <= max ? trimmed : trimmed[..max];
    }
}

/// <summary>
/// A completed reconciliation: on the statement date, the statement balance equals the book balance adjusted
/// for items not yet through the bank. Completing it locks the matches on or before that date.
/// </summary>
public sealed class BankReconciliation : ITenantOwned
{
    private BankReconciliation() { }

    public static BankReconciliation Complete(BankAccount account, DateOnly statementDate, decimal statementBalance, decimal bookBalance,
        decimal unclearedReceipts, decimal unclearedPayments, decimal bankOnlyItems, IReadOnlyList<BankStatementLine> statementLines, int unmatchedLines,
        string userId, DateTimeOffset now)
    {
        if (unmatchedLines > 0)
            throw new DomainException("unmatched_lines", $"{unmatchedLines} statement line(s) on or before {statementDate:yyyy-MM-dd} are not matched.");
        // Bank-only items: on the statement by this date but entered in the books later.
        var difference = statementBalance - (bookBalance - unclearedReceipts + unclearedPayments + bankOnlyItems);
        if (difference != 0)
            throw new DomainException("reconciliation_difference", $"The statement balance differs from the adjusted book balance by {difference}.");

        account.MarkReconciled(statementDate, statementBalance);
        var reconciliation = new BankReconciliation
        {
            Id = Guid.NewGuid(),
            CompanyId = account.CompanyId,
            BankAccountId = account.Id,
            StatementDate = statementDate,
            StatementBalance = statementBalance,
            BookBalance = bookBalance,
            UnclearedReceipts = unclearedReceipts,
            UnclearedPayments = unclearedPayments,
            CompletedBy = userId,
            CompletedAt = now,
        };
        foreach (var line in statementLines) line.MarkReconciled(reconciliation.Id);
        return reconciliation;
    }

    public Guid Id { get; private set; }
    public Guid TenantId { get; set; }
    public Guid CompanyId { get; private set; }
    public Guid BankAccountId { get; private set; }
    public DateOnly StatementDate { get; private set; }
    public decimal StatementBalance { get; private set; }
    public decimal BookBalance { get; private set; }
    public decimal UnclearedReceipts { get; private set; }
    public decimal UnclearedPayments { get; private set; }
    public string CompletedBy { get; private set; } = null!;
    public DateTimeOffset CompletedAt { get; private set; }
}
