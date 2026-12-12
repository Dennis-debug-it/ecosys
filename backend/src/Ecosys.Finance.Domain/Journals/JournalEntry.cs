using Ecosys.Finance.Domain.Common;

namespace Ecosys.Finance.Domain.Journals;

/// <summary>
/// A journal: the only way anything reaches the general ledger.
/// Drafts are editable. Once posted, a journal never changes; it is corrected only by reversal.
/// </summary>
public sealed class JournalEntry : ITenantOwned
{
    private readonly List<JournalLine> _lines = [];

    private JournalEntry() { }

    public static JournalEntry CreateDraft(
        Guid companyId,
        JournalType type,
        DateOnly entryDate,
        string description,
        string? reference,
        string createdBy,
        DateTimeOffset now) => new()
    {
        Id = Guid.NewGuid(),
        CompanyId = companyId,
        Type = type,
        Status = JournalStatus.Draft,
        EntryDate = Guard.Date(entryDate, "Journal date"),
        Description = Guard.Required(description, "Description", 500),
        Reference = Guard.Optional(reference, "Reference", 100),
        CreatedBy = Guard.Required(createdBy, "User", 100),
        CreatedAt = now,
    };

    /// <summary>Builds the reversal of a posted journal. The reversal is then posted through the posting engine.</summary>
    public static JournalEntry CreateReversal(JournalEntry original, DateOnly reversalDate, string reason, string userId, DateTimeOffset now)
    {
        if (original.Status != JournalStatus.Posted)
            throw new DomainException("not_posted", "Only a posted journal can be reversed.");
        if (original.Type == JournalType.Reversal)
            throw new DomainException("reverse_reversal", "A reversal cannot itself be reversed. Post a new journal instead.");
        if (reversalDate < original.EntryDate)
            throw new DomainException("validation", "A reversal cannot be dated before the journal it reverses.");

        var why = Guard.Required(reason, "Reason for reversal", 500);
        var reversal = CreateDraft(
            original.CompanyId,
            JournalType.Reversal,
            reversalDate,
            Truncate($"Reversal of {original.Number}: {why}", 500),
            original.Reference,
            userId,
            now);
        reversal.ReversesJournalId = original.Id;
        reversal.ReversalReason = why;

        var lineNumber = 1;
        foreach (var line in original._lines.OrderBy(l => l.LineNumber))
            reversal._lines.Add(line.Reversed(lineNumber++));
        reversal.StampLines(original.Type == JournalType.Closing);

        return reversal;
    }

    public Guid Id { get; private set; }
    public Guid TenantId { get; set; }
    public Guid CompanyId { get; private set; }

    /// <summary>Gap-free number, assigned when the journal is posted.</summary>
    public string? Number { get; private set; }

    public JournalType Type { get; private set; }
    public JournalStatus Status { get; private set; }
    public DateOnly EntryDate { get; private set; }

    /// <summary>The accounting period the journal posted into.</summary>
    public Guid? PeriodId { get; private set; }

    public string Description { get; private set; } = null!;
    public string? Reference { get; private set; }

    /// <summary>The Ecosys product or external system that produced a system journal, for example "HRMIS".</summary>
    public string? SourceSystem { get; private set; }

    /// <summary>The document in the source system, for example a payroll run or invoice number.</summary>
    public string? SourceReference { get; private set; }

    /// <summary>Caller-chosen key. Repeating a posting with the same key returns the original journal.</summary>
    public string? IdempotencyKey { get; private set; }

    /// <summary>Hash of the posting request, to tell a safe retry from a different request reusing a key.</summary>
    public string? RequestHash { get; private set; }

    public Guid? ReversesJournalId { get; private set; }
    public string? ReversalReason { get; private set; }

    /// <summary>
    /// For accruals and prepayments: when the journal posts, its reversal is posted at once, dated this day
    /// (normally the first day of the next period).
    /// </summary>
    public DateOnly? AutoReverseOn { get; private set; }

    public string CreatedBy { get; private set; } = null!;
    public DateTimeOffset CreatedAt { get; private set; }
    public string? SubmittedBy { get; private set; }
    public DateTimeOffset? SubmittedAt { get; private set; }
    public string? PostedBy { get; private set; }
    public DateTimeOffset? PostedAt { get; private set; }

    /// <summary>Optimistic concurrency token (PostgreSQL xmin).</summary>
    public uint Version { get; private set; }

    public IReadOnlyList<JournalLine> Lines => _lines;

    public JournalBalance Balance => new(_lines.Sum(l => l.BaseDebit), _lines.Sum(l => l.BaseCredit));

    public void SetSource(string sourceSystem, string sourceReference, string idempotencyKey, string requestHash)
    {
        if (Type is not (JournalType.System or JournalType.Closing))
            throw new DomainException("validation", "Only system and closing journals carry a source and idempotency key.");
        SourceSystem = Guard.Required(sourceSystem, "Source system", 50);
        SourceReference = Guard.Required(sourceReference, "Source reference", 100);
        IdempotencyKey = Guard.Required(idempotencyKey, "Idempotency key", 200);
        RequestHash = Guard.Required(requestHash, "Request hash", 64);
    }

    public void UpdateHeader(DateOnly entryDate, string description, string? reference, DateOnly? autoReverseOn = null)
    {
        EnsureDraft();
        EntryDate = Guard.Date(entryDate, "Journal date");
        Description = Guard.Required(description, "Description", 500);
        Reference = Guard.Optional(reference, "Reference", 100);
        SetAutoReverse(autoReverseOn);
        StampLines();
    }

    private void StampLines(bool? closing = null)
    {
        // A reversal of a closing journal is marked when it is created; its lines keep the mark from then on.
        var isClosing = closing ?? (Type == JournalType.Closing || _lines.Any(l => l.IsClosing));
        foreach (var line in _lines) line.Stamp(CompanyId, EntryDate, Status == JournalStatus.Posted, isClosing);
    }

    public void SetAutoReverse(DateOnly? reverseOn)
    {
        EnsureDraft();
        if (reverseOn is { } date && date <= EntryDate)
            throw new DomainException("validation", "The automatic reversal date must be after the journal date.");
        if (reverseOn is not null && Type is not (JournalType.Manual or JournalType.System))
            throw new DomainException("validation", "Only manual and system journals can reverse automatically.");
        AutoReverseOn = reverseOn;
    }

    /// <summary>Replaces every line. Base amounts are computed now, at the rate on each line.</summary>
    public void ReplaceLines(IEnumerable<JournalLineSpec> specs, CurrencyContext currencies)
    {
        EnsureDraft();
        var lines = specs.Select((spec, i) => JournalLine.From(spec, i + 1, currencies)).ToList();
        if (lines.Count < 2)
            throw new DomainException("validation", "A journal needs at least two lines.");
        _lines.Clear();
        _lines.AddRange(lines);
        StampLines();
    }

    public void Submit(string userId, DateTimeOffset now, CurrencyContext currencies)
    {
        if (Type != JournalType.Manual)
            throw new DomainException("validation", "Only manual journals go through approval.");
        EnsureDraft();
        if (_lines.Count < 2)
            throw new DomainException("validation", "A journal needs at least two lines.");
        _ = RoundingDifference(currencies);
        Status = JournalStatus.Submitted;
        SubmittedBy = Guard.Required(userId, "User", 100);
        SubmittedAt = now;
    }

    /// <summary>An approver sends a submitted journal back to its maker for changes.</summary>
    public void ReturnToDraft()
    {
        if (Status != JournalStatus.Submitted)
            throw new DomainException("not_submitted", "Only a submitted journal can be returned to draft.");
        Status = JournalStatus.Draft;
        SubmittedBy = null;
        SubmittedAt = null;
    }

    /// <summary>
    /// Final checks and the move to Posted. Called only by the posting engine, inside the posting
    /// transaction, after it has checked the period and the accounts and taken the next number.
    /// A difference of at most one base-currency minor unit per foreign-currency line is
    /// conversion rounding and goes to the company's rounding account; anything larger is refused.
    /// </summary>
    public void Post(string number, Guid periodId, string postedBy, DateTimeOffset now, Guid? roundingAccountId, CurrencyContext currencies)
    {
        if (Status == JournalStatus.Posted)
            throw new ConflictException("already_posted", $"Journal {Number} is already posted.");

        if (Type == JournalType.Manual)
        {
            if (Status != JournalStatus.Submitted)
                throw new DomainException("not_submitted", "A manual journal must be submitted for approval before it is posted.");
            if (string.Equals(postedBy, CreatedBy, StringComparison.OrdinalIgnoreCase))
                throw new DomainException("segregation_of_duties", "The person who created a journal cannot also approve and post it.");
        }

        if (_lines.Count < 2)
            throw new DomainException("validation", "A journal needs at least two lines.");

        var difference = RoundingDifference(currencies);
        if (difference != 0m)
        {
            if (roundingAccountId is null)
                throw new DomainException("rounding_account_missing", $"The journal is out by {Math.Abs(difference)} {currencies.BaseCurrency} from currency conversion, and the company has no rounding account set.");
            _lines.Add(JournalLine.Rounding(_lines.Count + 1, roundingAccountId.Value, difference, currencies.BaseCurrency));
        }

        Number = Guard.Required(number, "Journal number", 40);
        PeriodId = periodId;
        PostedBy = Guard.Required(postedBy, "User", 100);
        PostedAt = now;
        Status = JournalStatus.Posted;
        StampLines();
    }

    private void EnsureDraft()
    {
        if (Status != JournalStatus.Draft)
            throw new DomainException("not_draft", $"Journal is {Status.ToString().ToLowerInvariant()} and can no longer be changed.");
    }

    /// <summary>
    /// The base-currency difference that is conversion rounding: zero for a balanced journal.
    /// Throws when the journal is out by more than one base minor unit per foreign-currency line.
    /// </summary>
    private decimal RoundingDifference(CurrencyContext currencies)
    {
        var difference = Balance.Difference;
        if (difference == 0m) return 0m;

        var foreignLines = _lines.Count(l => l.CurrencyCode != currencies.BaseCurrency);
        var tolerance = foreignLines * Money.MinorUnit(currencies.BaseDecimals);
        if (foreignLines == 0 || Math.Abs(difference) > tolerance)
            throw Unbalanced(currencies.BaseCurrency);
        return difference;
    }

    private DomainException Unbalanced(string currency)
    {
        var b = Balance;
        return new DomainException("unbalanced", $"Debits ({b.BaseDebit} {currency}) do not equal credits ({b.BaseCredit} {currency}).");
    }

    private static string Truncate(string value, int max) => value.Length <= max ? value : value[..max];
}
