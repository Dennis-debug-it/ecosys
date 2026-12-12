using Ecosys.Finance.Domain.Approvals;
using Ecosys.Finance.Domain.Common;
using Ecosys.Finance.Domain.Journals;
using Ecosys.Finance.Infrastructure.Persistence;
using Ecosys.Finance.Infrastructure.Services.Scheduling;
using Ecosys.Finance.Infrastructure.Tenancy;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace Ecosys.Finance.Infrastructure.Services.Ledger;

public sealed record RecurringJournalRequest(
    string Name,
    string Description,
    string? Reference,
    RecurrenceFrequency Frequency,
    int Interval,
    DateOnly StartDate,
    DateOnly? EndDate,
    int? Occurrences,
    IReadOnlyList<RecurringJournalLine> Lines);

/// <summary>Recurring journal templates, and the scheduled job that posts their occurrences when due.</summary>
public sealed class RecurringJournalService(
    FinanceDbContext db,
    CompanyContext companies,
    JournalLineResolver resolver,
    PostingEngine engine,
    ApprovalPolicy approvals,
    ICurrentUser user,
    TimeProvider clock,
    ILogger<RecurringJournalService> logger,
    Messaging.Notifier notifier) : IScheduledJob
{
    /// <summary>The most occurrences one template posts in one run, so a long-paused template catches up gradually.</summary>
    public const int MaxCatchUp = 36;

    public string Name => "recurring-journals";

    public async Task<List<RecurringJournal>> ListAsync(Guid companyId, CancellationToken ct)
    {
        await companies.EnsureExistsAsync(companyId, ct);
        return await db.RecurringJournals.AsNoTracking().Where(r => r.CompanyId == companyId).OrderBy(r => r.Name).ToListAsync(ct);
    }

    public async Task<RecurringJournal> GetAsync(Guid companyId, Guid id, CancellationToken ct) =>
        await db.RecurringJournals.SingleOrDefaultAsync(r => r.Id == id && r.CompanyId == companyId, ct)
        ?? throw new NotFoundException("Recurring journal", id);

    /// <summary>The journals an occurrence has posted, newest first.</summary>
    public async Task<List<JournalEntry>> JournalsAsync(Guid companyId, Guid id, CancellationToken ct)
    {
        await GetAsync(companyId, id, ct);
        var prefix = KeyPrefix(id);
        return await db.JournalEntries.AsNoTracking()
            .Where(j => j.CompanyId == companyId && j.IdempotencyKey != null && j.IdempotencyKey.StartsWith(prefix))
            .Include(j => j.Lines.OrderBy(l => l.LineNumber))
            .OrderByDescending(j => j.EntryDate)
            .ToListAsync(ct);
    }

    public async Task<RecurringJournal> CreateAsync(Guid companyId, RecurringJournalRequest request, CancellationToken ct)
    {
        var company = await companies.GetAsync(companyId, ct);
        await ValidateLinesAsync(companyId, request.Lines, ct);
        var template = RecurringJournal.Create(companyId, request.Name, request.Description, request.Reference, request.Frequency,
            request.Interval, request.StartDate, request.EndDate, request.Occurrences, request.Lines ?? [], user.UserId, clock.GetUtcNow());
        db.RecurringJournals.Add(template);
        notifier.ToAudience(companyId, Messaging.Audiences.JournalApprovers, "Approval", "Recurring journal awaiting approval",
            $"{template.Name}, set up by {user.UserId}.", $"/recurring-journals/{template.Id}");
        await JobTenant.EnsureAsync(db, JobTenant.Scheduler, company.TenantId, ct);
        await db.SaveChangesAsync(ct);
        return template;
    }

    public async Task<RecurringJournal> UpdateAsync(Guid companyId, Guid id, RecurringJournalRequest request, CancellationToken ct)
    {
        var template = await GetAsync(companyId, id, ct);
        await ValidateLinesAsync(companyId, request.Lines, ct);
        template.Update(request.Name, request.Description, request.Reference, request.Frequency, request.Interval,
            request.StartDate, request.EndDate, request.Occurrences, request.Lines ?? []);
        await SaveAsync(ct);
        return template;
    }

    public async Task DeleteAsync(Guid companyId, Guid id, CancellationToken ct)
    {
        var template = await GetAsync(companyId, id, ct);
        if (template.PostedCount > 0)
            throw new DomainException("recurring_has_postings", "This recurring journal has posted journals. End it instead of deleting it.");
        db.RecurringJournals.Remove(template);
        await SaveAsync(ct);
    }

    /// <summary>Approves the template. The approver needs a manual journal approval limit covering one occurrence.</summary>
    public async Task<RecurringJournal> ApproveAsync(Guid companyId, Guid id, CancellationToken ct)
    {
        var company = await companies.GetAsync(companyId, ct);
        var template = await GetAsync(companyId, id, ct);
        await ValidateLinesAsync(companyId, template.Lines, ct);
        await approvals.EnsureCanApproveAsync(companyId, ApprovalDocumentType.ManualJournal, user.UserId, template.Total, company.BaseCurrency, ct, template.Id);
        template.Activate(user.UserId, clock.GetUtcNow());
        await SaveAsync(ct);
        return template;
    }

    public Task<RecurringJournal> PauseAsync(Guid companyId, Guid id, CancellationToken ct) => ChangeAsync(companyId, id, t => t.Pause(), ct);

    public Task<RecurringJournal> ResumeAsync(Guid companyId, Guid id, CancellationToken ct) => ChangeAsync(companyId, id, t => t.Resume(), ct);

    public Task<RecurringJournal> EndAsync(Guid companyId, Guid id, CancellationToken ct) => ChangeAsync(companyId, id, t => t.End(), ct);

    public Task RunAsync(CancellationToken ct) => ProcessDueAsync(BusinessDate.Today(clock), null, ct);

    /// <summary>Posts every occurrence due on or before the day, for one company or all of the tenant's companies.</summary>
    public async Task<int> ProcessDueAsync(DateOnly today, Guid? companyId, CancellationToken ct)
    {
        var due = await db.RecurringJournals.AsNoTracking()
            .Where(r => r.Status == RecurringStatus.Active && r.NextRunDate <= today && (companyId == null || r.CompanyId == companyId))
            .Select(r => r.Id)
            .ToListAsync(ct);
        var posted = 0;
        foreach (var id in due)
            posted += await ProcessTemplateAsync(id, today, ct);
        return posted;
    }

    private async Task<int> ProcessTemplateAsync(Guid id, DateOnly today, CancellationToken ct)
    {
        var posted = 0;
        while (posted < MaxCatchUp)
        {
            db.ChangeTracker.Clear();
            string? failure = null;
            await using (var transaction = await db.Database.BeginTransactionAsync(ct))
            {
                // SKIP LOCKED: another worker is already posting this template.
                var locked = await db.Database.QuerySingleOrDefaultAsync(
                    "SELECT status FROM recurring_journals WHERE id = @p0 FOR UPDATE SKIP LOCKED", r => r.GetString(0), ct, id);
                if (locked is null) return posted;

                var template = await db.RecurringJournals.SingleAsync(r => r.Id == id, ct);
                if (!template.IsDue(today)) return posted;

                try
                {
                    var company = await companies.GetAsync(template.CompanyId, ct);
                    var date = template.NextRunDate!.Value;
                    var number = template.PostedCount + 1;
                    var lines = template.Lines
                        .Select(l => new JournalLineSpec(l.AccountId, l.Debit, l.Credit, company.BaseCurrency, 1m, l.BranchId, l.Description, Dimensions: l.Dimensions))
                        .ToList();
                    await engine.PostDocumentAsync(company, new DocumentPosting("GL", Truncate($"{template.Name} #{number}", 100),
                        $"{KeyPrefix(template.Id)}{template.PostedCount}", date, template.Description, template.Reference, lines), ct);
                    template.RecordPosted(clock.GetUtcNow());
                    await db.SaveChangesAsync(ct);
                    await transaction.CommitAsync(ct);
                    posted++;
                }
                catch (DomainException ex)
                {
                    await transaction.RollbackAsync(ct);
                    failure = ex.Message;
                }
            }

            if (failure is not null)
            {
                // Record why, and try again on the next run (for example once the period is reopened).
                db.ChangeTracker.Clear();
                var template = await db.RecurringJournals.SingleAsync(r => r.Id == id, ct);
                template.RecordFailure(failure, clock.GetUtcNow());
                await db.SaveChangesAsync(ct);
                logger.LogWarning("Recurring journal {Name} ({Id}) could not post: {Error}", template.Name, id, failure);
                return posted;
            }
        }
        return posted;
    }

    private async Task ValidateLinesAsync(Guid companyId, IReadOnlyList<RecurringJournalLine>? lines, CancellationToken ct)
    {
        if (lines is null || lines.Count < 2)
            throw new DomainException("validation", "A journal needs at least two lines.");
        var company = await companies.GetAsync(companyId, ct);
        // Checked as a manual journal: a recurring journal may not post to control accounts.
        await resolver.ValidateAsync(companyId, lines.Select(l => new LineCheck(l.AccountId, company.BaseCurrency, l.BranchId, l.Dimensions)), JournalType.Manual, ct);
    }

    private async Task<RecurringJournal> ChangeAsync(Guid companyId, Guid id, Action<RecurringJournal> change, CancellationToken ct)
    {
        var template = await GetAsync(companyId, id, ct);
        change(template);
        await SaveAsync(ct);
        return template;
    }

    private async Task SaveAsync(CancellationToken ct)
    {
        try
        {
            await db.SaveChangesAsync(ct);
        }
        catch (DbUpdateConcurrencyException)
        {
            throw new ConflictException("concurrent_change", "The recurring journal was changed by someone else. Reload and try again.");
        }
    }

    public static string KeyPrefix(Guid id) => $"gl:recurring:{id}:";

    private static string Truncate(string value, int max) => value.Length <= max ? value : value[..max];
}
