using System.Data;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using Ecosys.Finance.Domain.Approvals;
using Ecosys.Finance.Domain.Common;
using Ecosys.Finance.Domain.Journals;
using Ecosys.Finance.Domain.Periods;
using Ecosys.Finance.Domain.Setup;
using Ecosys.Finance.Infrastructure.Persistence;
using Ecosys.Finance.Infrastructure.Persistence.Configurations;
using Ecosys.Finance.Infrastructure.Tenancy;
using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace Ecosys.Finance.Infrastructure.Services;

/// <summary>A journal produced by a sub-ledger document (invoice, bill, receipt, payment, transfer).</summary>
public sealed record DocumentPosting(
    string SourceSystem,
    string SourceReference,
    string IdempotencyKey,
    DateOnly EntryDate,
    string Description,
    string? Reference,
    IReadOnlyList<JournalLineSpec> Lines,
    JournalType Type = JournalType.System,
    DateOnly? AutoReverseOn = null);

/// <summary>
/// The one way into the general ledger. Every posting, from any module, runs in a database transaction that:
/// <list type="number">
/// <item>finds the period for the entry date and holds a share lock on it, so it cannot close mid-posting;</item>
/// <item>re-checks every account and branch;</item>
/// <item>takes the next gap-free number under a row lock;</item>
/// <item>applies the domain's final balance checks and marks the journal posted.</item>
/// </list>
/// A failure at any step rolls everything back, including the number and the source document.
/// </summary>
public sealed class PostingEngine(
    FinanceDbContext db,
    CompanyContext companies,
    JournalService journals,
    JournalLineResolver resolver,
    DocumentNumbering numbering,
    ApprovalPolicy approvals,
    ICurrentUser user,
    TimeProvider clock,
    Messaging.Notifier notifier)
{
    /// <summary>Approves and posts a submitted manual journal. The approver must not be its creator.</summary>
    public async Task<JournalEntry> PostAsync(Guid companyId, Guid journalId, CancellationToken ct)
    {
        var company = await companies.GetAsync(companyId, ct);
        var journal = await journals.GetAsync(companyId, journalId, ct);
        if (journal.Status == JournalStatus.Posted)
            throw new ConflictException("already_posted", $"Journal {journal.Number} is already posted.");
        await approvals.EnsureCanApproveAsync(companyId, ApprovalDocumentType.ManualJournal, user.UserId,
            journal.Balance.BaseDebit, company.BaseCurrency, ct, journal.Id);

        await ExecuteInTransactionAsync(async () =>
        {
            notifier.ToUser(companyId, journal.CreatedBy, "Approval", "Journal approved", $"{journal.Description} was approved and posted by {user.UserId}.",
                $"/journals/{journal.Id}");
            await PostCoreAsync(journal, company, ct);
            await AutoReverseAsync(company, journal, ct);
        }, ct);
        return journal;
    }

    /// <summary>
    /// Posts the reversal of an accrual or prepayment in the same transaction as the journal, dated its reversal day.
    /// If that day's period is missing or closed, the journal does not post either.
    /// </summary>
    private async Task AutoReverseAsync(Company company, JournalEntry journal, CancellationToken ct)
    {
        if (journal.AutoReverseOn is not { } date) return;
        var reversal = JournalEntry.CreateReversal(journal, date, "Automatic reversal", user.UserId, clock.GetUtcNow());
        db.JournalEntries.Add(reversal);
        await PostCoreAsync(reversal, company, ct);
    }

    /// <summary>
    /// Posts a journal from an integration in one step. Idempotent: a retry with the same key and content
    /// returns the original journal (Created is false); the same key with different content is refused.
    /// </summary>
    public async Task<(JournalEntry Journal, bool Created)> PostSystemAsync(Guid companyId, SystemPostingRequest request, CancellationToken ct)
    {
        var company = await companies.GetAsync(companyId, ct);
        var key = request.IdempotencyKey?.Trim();
        if (string.IsNullOrEmpty(key))
            throw new DomainException("validation", "An idempotency key is required.");
        var hash = RequestHash(request);

        if (await FindByKeyAsync(companyId, key, ct) is { } existing)
            return (EnsureSameRequest(existing, hash), false);

        var journal = JournalEntry.CreateDraft(companyId, JournalType.System, request.EntryDate, request.Description,
            request.Reference, user.UserId, clock.GetUtcNow());
        journal.SetSource(request.SourceSystem, request.SourceReference, key, hash);
        var specs = await resolver.ResolveAsync(company, request.EntryDate, request.Lines, JournalType.System, ct);
        journal.ReplaceLines(specs, await companies.CurrenciesAsync(company, ct));

        try
        {
            db.JournalEntries.Add(journal);
            await ExecuteInTransactionAsync(() => PostCoreAsync(journal, company, ct), ct);
            return (journal, true);
        }
        catch (DbUpdateException ex) when (IsUniqueViolation(ex, IndexNames.JournalIdempotencyKey))
        {
            // A concurrent request with the same key won the race. Return its journal.
            db.ChangeTracker.Clear();
            var winner = await FindByKeyAsync(companyId, key, ct)
                ?? throw new ConflictException("idempotency_race", "A concurrent posting with this key failed. Retry the request.");
            return (EnsureSameRequest(winner, hash), false);
        }
    }

    /// <summary>
    /// Posts the journal of a sub-ledger document. Call inside <see cref="ExecuteInTransactionAsync"/> together
    /// with the document's own changes, so both commit or neither does. The idempotency key (for example
    /// "ar:invoice:{id}") makes posting a document twice impossible.
    /// </summary>
    public async Task<JournalEntry> PostDocumentAsync(Company company, DocumentPosting posting, CancellationToken ct)
    {
        if (db.Database.CurrentTransaction is null)
            throw new InvalidOperationException("Document postings must run inside ExecuteInTransactionAsync.");
        if (await db.JournalEntries.AnyAsync(j => j.CompanyId == company.Id && j.IdempotencyKey == posting.IdempotencyKey, ct))
            throw new ConflictException("already_posted", $"{posting.SourceReference} has already been posted.");

        var journal = JournalEntry.CreateDraft(company.Id, posting.Type, posting.EntryDate, posting.Description,
            posting.Reference, user.UserId, clock.GetUtcNow());
        journal.SetSource(posting.SourceSystem, posting.SourceReference, posting.IdempotencyKey, Hash(posting.IdempotencyKey));
        journal.ReplaceLines(posting.Lines, await companies.CurrenciesAsync(company, ct));
        journal.SetAutoReverse(posting.AutoReverseOn);
        db.JournalEntries.Add(journal);
        await PostCoreAsync(journal, company, ct);
        await AutoReverseAsync(company, journal, ct);
        return journal;
    }

    /// <summary>Posts a mirror-image journal that cancels a posted journal. Each journal can be reversed once.</summary>
    public async Task<JournalEntry> ReverseAsync(Guid companyId, Guid journalId, ReverseJournalRequest request, CancellationToken ct)
    {
        var company = await companies.GetAsync(companyId, ct);
        var original = await journals.GetAsync(companyId, journalId, ct);
        if (original.Type == JournalType.System && original.SourceSystem is "AR" or "AP" or "CASH" or Tax.VatSettlementService.SourceSystem)
            throw new DomainException("subledger_journal", original.SourceSystem == Tax.VatSettlementService.SourceSystem
                ? $"Journal {original.Number} is a VAT settlement. Reverse the settlement on the VAT return instead."
                : $"Journal {original.Number} belongs to a {original.SourceSystem} document. Reverse or void the document instead.");
        return await ReverseCoreAsync(company, original, request, ct);
    }

    /// <summary>Reverses without the sub-ledger guard, for sub-ledger services voiding their own documents.</summary>
    internal async Task<JournalEntry> ReverseCoreAsync(Company company, JournalEntry original, ReverseJournalRequest request, CancellationToken ct)
    {
        if (await db.JournalEntries.AnyAsync(j => j.ReversesJournalId == original.Id, ct))
            throw new ConflictException("already_reversed", $"Journal {original.Number} has already been reversed.");

        var reversal = JournalEntry.CreateReversal(original, request.ReversalDate, request.Reason, user.UserId, clock.GetUtcNow());
        try
        {
            db.JournalEntries.Add(reversal);
            await ExecuteInTransactionAsync(() => PostCoreAsync(reversal, company, ct), ct);
            return reversal;
        }
        catch (DbUpdateException ex) when (IsUniqueViolation(ex, IndexNames.JournalReversal))
        {
            throw new ConflictException("already_reversed", $"Journal {original.Number} has already been reversed.");
        }
    }

    /// <summary>Runs work in one transaction, joining the current one if a caller already started it.</summary>
    public async Task ExecuteInTransactionAsync(Func<Task> work, CancellationToken ct)
    {
        if (db.Database.CurrentTransaction is not null)
        {
            await work();
            return;
        }

        await using var transaction = await db.Database.BeginTransactionAsync(IsolationLevel.ReadCommitted, ct);
        try
        {
            await work();
            await transaction.CommitAsync(ct);
        }
        catch (DbUpdateConcurrencyException)
        {
            throw new ConflictException("concurrent_change", "The record was changed by someone else. Reload and try again.");
        }
    }

    private async Task PostCoreAsync(JournalEntry journal, Company company, CancellationToken ct)
    {
        var period = await db.AccountingPeriods.AsNoTracking()
            .SingleOrDefaultAsync(p => p.CompanyId == company.Id && p.StartDate <= journal.EntryDate && p.EndDate >= journal.EntryDate, ct)
            ?? throw new DomainException("no_period", $"No accounting period covers {journal.EntryDate:yyyy-MM-dd}. Create the fiscal year first.");

        // Share lock: concurrent postings proceed together, but a close waits until they commit.
        var state = await db.Database.QuerySingleOrDefaultAsync(
            "SELECT status, closed_subledgers FROM accounting_periods WHERE id = @p0 AND tenant_id = @p1 FOR SHARE",
            r => (Status: r.GetString(0), Closed: (Subledger)r.GetInt32(1)), ct, period.Id, company.TenantId);
        if (state.Status != nameof(PeriodStatus.Open))
            throw new DomainException("period_closed", $"Period {period.Name} is closed.");
        // A closed sub-ledger stops its own postings; general ledger adjustments still go through until the period closes.
        var ledger = Subledgers.Of(journal.SourceSystem);
        if (ledger != Subledger.None && state.Closed.HasFlag(ledger))
            throw new DomainException("subledger_closed", $"{ledger.Label()} is closed for {period.Name}. Date the entry in an open period, or reopen {ledger.Label().ToLowerInvariant()}.");

        var currencies = await companies.CurrenciesAsync(company, ct);
        var number = await numbering.NextAsync(company.TenantId, company.Id, journal.EntryDate, DocumentNumbering.Journal, ct);
        journal.Post(number, period.Id, user.UserId, clock.GetUtcNow(), company.RoundingAccountId, currencies);

        // Re-check accounts inside the transaction: one may have been deactivated since the draft was saved.
        await resolver.ValidateAsync(company.Id, journal.Lines.Select(l => new LineCheck(l.AccountId, l.CurrencyCode, l.BranchId, l.Dimensions)), journal.Type, ct);

        await db.SaveChangesAsync(ct);
    }

    private Task<JournalEntry?> FindByKeyAsync(Guid companyId, string key, CancellationToken ct) =>
        db.JournalEntries.AsNoTracking()
            .Include(j => j.Lines.OrderBy(l => l.LineNumber))
            .SingleOrDefaultAsync(j => j.CompanyId == companyId && j.IdempotencyKey == key, ct);

    private static JournalEntry EnsureSameRequest(JournalEntry existing, string hash) =>
        existing.RequestHash == hash
            ? existing
            : throw new ConflictException("idempotency_key_reused",
                $"Idempotency key '{existing.IdempotencyKey}' was already used for a different posting (journal {existing.Number}).");

    private static bool IsUniqueViolation(DbUpdateException ex, string indexName) =>
        ex.InnerException is PostgresException { SqlState: PostgresErrorCodes.UniqueViolation } pg && pg.ConstraintName == indexName;

    private static string Hash(string text) => Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(text)));

    /// <summary>SHA-256 of the request in canonical form. Amounts are normalised, so 10 and 10.00 hash the same.</summary>
    internal static string RequestHash(SystemPostingRequest request)
    {
        static string N(decimal? value) => value?.ToString("0.############################", CultureInfo.InvariantCulture) ?? "";
        static string S(string? value) => (value ?? "").Trim().Replace("|", "||", StringComparison.Ordinal);

        var text = new StringBuilder()
            .Append(S(request.SourceSystem)).Append('|')
            .Append(S(request.SourceReference)).Append('|')
            .Append(request.EntryDate.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)).Append('|')
            .Append(S(request.Description)).Append('|')
            .Append(S(request.Reference));
        foreach (var line in request.Lines ?? [])
        {
            text.Append('\n').Append(line.AccountId).Append('|').Append(N(line.Debit)).Append('|').Append(N(line.Credit)).Append('|')
                .Append(S(line.CurrencyCode).ToUpperInvariant()).Append('|').Append(N(line.ExchangeRate)).Append('|')
                .Append(line.BranchId).Append('|').Append(S(line.Description));
            // Appended only when present, so hashes of postings made before dimensions existed still match.
            if (!line.Dimensions.IsEmpty)
                text.Append('|').Append(line.CostCentreId).Append('|').Append(line.DepartmentId).Append('|').Append(line.ProjectId);
        }

        return Hash(text.ToString());
    }
}
