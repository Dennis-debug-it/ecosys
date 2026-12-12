using Ecosys.Finance.Domain.Common;
using Ecosys.Finance.Domain.Journals;
using Ecosys.Finance.Infrastructure.Persistence;
using Ecosys.Finance.Infrastructure.Tenancy;
using Microsoft.EntityFrameworkCore;

namespace Ecosys.Finance.Infrastructure.Services;

public sealed record JournalQuery(JournalStatus? Status, DateOnly? From, DateOnly? To, string? Search, int Page = 1, int PageSize = 50);

/// <summary>The manual journal workflow before posting: draft, edit, submit, return, delete.</summary>
public sealed class JournalService(
    FinanceDbContext db,
    CompanyContext companies,
    JournalLineResolver resolver,
    ICurrentUser user,
    TimeProvider clock,
    Messaging.Notifier notifier)
{
    public async Task<(List<JournalEntry> Items, int Total)> ListAsync(Guid companyId, JournalQuery query, CancellationToken ct)
    {
        await companies.EnsureExistsAsync(companyId, ct);
        var q = db.JournalEntries.AsNoTracking().Where(j => j.CompanyId == companyId);
        if (query.Status is { } status) q = q.Where(j => j.Status == status);
        if (query.From is { } from) q = q.Where(j => j.EntryDate >= from);
        if (query.To is { } to) q = q.Where(j => j.EntryDate <= to);
        if (!string.IsNullOrWhiteSpace(query.Search))
        {
            var term = $"%{query.Search.Trim()}%";
            q = q.Where(j => EF.Functions.ILike(j.Description, term)
                || (j.Number != null && EF.Functions.ILike(j.Number, term))
                || (j.Reference != null && EF.Functions.ILike(j.Reference, term))
                || (j.SourceReference != null && EF.Functions.ILike(j.SourceReference, term)));
        }

        var pageSize = Math.Clamp(query.PageSize, 1, 200);
        var page = Math.Max(query.Page, 1);
        var total = await q.CountAsync(ct);
        var items = await q
            .Include(j => j.Lines.OrderBy(l => l.LineNumber))
            .OrderByDescending(j => j.EntryDate).ThenByDescending(j => j.CreatedAt)
            .Skip((page - 1) * pageSize).Take(pageSize)
            .AsSplitQuery()
            .ToListAsync(ct);
        return (items, total);
    }

    public async Task<JournalEntry> GetAsync(Guid companyId, Guid journalId, CancellationToken ct) =>
        await db.JournalEntries
            .Include(j => j.Lines.OrderBy(l => l.LineNumber))
            .SingleOrDefaultAsync(j => j.Id == journalId && j.CompanyId == companyId, ct)
        ?? throw new NotFoundException("Journal", journalId);

    public async Task<JournalEntry> CreateDraftAsync(Guid companyId, JournalDraftRequest request, CancellationToken ct)
    {
        var company = await companies.GetAsync(companyId, ct);
        var journal = JournalEntry.CreateDraft(companyId, JournalType.Manual, request.EntryDate, request.Description,
            request.Reference, user.UserId, clock.GetUtcNow());
        journal.SetAutoReverse(request.AutoReverseOn);
        var specs = await resolver.ResolveAsync(company, request.EntryDate, request.Lines, JournalType.Manual, ct);
        journal.ReplaceLines(specs, await companies.CurrenciesAsync(company, ct));

        db.JournalEntries.Add(journal);
        await db.SaveChangesAsync(ct);
        return journal;
    }

    public async Task<JournalEntry> UpdateDraftAsync(Guid companyId, Guid journalId, JournalDraftRequest request, CancellationToken ct)
    {
        var company = await companies.GetAsync(companyId, ct);
        var journal = await GetAsync(companyId, journalId, ct);
        journal.UpdateHeader(request.EntryDate, request.Description, request.Reference, request.AutoReverseOn);
        var specs = await resolver.ResolveAsync(company, request.EntryDate, request.Lines, journal.Type, ct);
        journal.ReplaceLines(specs, await companies.CurrenciesAsync(company, ct));
        await SaveAsync(ct);
        return journal;
    }

    public async Task DeleteDraftAsync(Guid companyId, Guid journalId, CancellationToken ct)
    {
        var journal = await GetAsync(companyId, journalId, ct);
        if (journal.Status != JournalStatus.Draft)
            throw new DomainException("not_draft", "Only a draft journal can be deleted.");
        db.JournalEntries.Remove(journal);
        await SaveAsync(ct);
    }

    public async Task<JournalEntry> SubmitAsync(Guid companyId, Guid journalId, CancellationToken ct)
    {
        var company = await companies.GetAsync(companyId, ct);
        var journal = await GetAsync(companyId, journalId, ct);
        journal.Submit(user.UserId, clock.GetUtcNow(), await companies.CurrenciesAsync(company, ct));
        notifier.ToAudience(companyId, Messaging.Audiences.JournalApprovers, "Approval", "Journal awaiting approval",
            $"{journal.Description} ({journal.Balance.BaseDebit:#,##0.00} {company.BaseCurrency}), submitted by {user.UserId}.", $"/journals/{journal.Id}");
        await SaveAsync(ct);
        return journal;
    }

    public async Task<JournalEntry> ReturnToDraftAsync(Guid companyId, Guid journalId, CancellationToken ct)
    {
        var journal = await GetAsync(companyId, journalId, ct);
        journal.ReturnToDraft();
        notifier.ToUser(companyId, journal.CreatedBy, "Approval", "Journal returned to you", $"{journal.Description} was returned by {user.UserId}.",
            $"/journals/{journal.Id}");
        await SaveAsync(ct);
        return journal;
    }

    private async Task SaveAsync(CancellationToken ct)
    {
        try
        {
            await db.SaveChangesAsync(ct);
        }
        catch (DbUpdateConcurrencyException)
        {
            throw new ConflictException("concurrent_change", "The journal was changed by someone else. Reload and try again.");
        }
    }
}
