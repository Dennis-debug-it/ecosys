using Ecosys.Finance.Domain.Banking;
using Ecosys.Finance.Domain.Common;
using Ecosys.Finance.Domain.Journals;
using Ecosys.Finance.Domain.Periods;
using Ecosys.Finance.Domain.Trade;
using Ecosys.Finance.Infrastructure.Persistence;
using Ecosys.Finance.Infrastructure.Reporting;
using Ecosys.Finance.Infrastructure.Services.Assets;
using Ecosys.Finance.Infrastructure.Tenancy;
using Microsoft.EntityFrameworkCore;

namespace Ecosys.Finance.Infrastructure.Services;

/// <summary>Where one sub-ledger stands for a period close: closed, or the problems that stop it closing.</summary>
public sealed record SubledgerCloseStatus(Subledger Ledger, string Label, bool Closed, IReadOnlyList<string> Problems)
{
    public bool Ready => Closed || Problems.Count == 0;
}

public sealed record PeriodCloseChecklist(Guid PeriodId, string Period, PeriodStatus Status, int PendingJournals, IReadOnlyList<SubledgerCloseStatus> Subledgers)
{
    public bool ReadyToClose => Status == PeriodStatus.Open && PendingJournals == 0 && Subledgers.All(s => s.Ready);
}

/// <summary>
/// Periods close in order: each sub-ledger (receivables, payables, cash, fixed assets) closes once it reconciles to its
/// control accounts and nothing is waiting in it, then the general ledger. Closing the period closes any sub-ledger still
/// open, after the same checks.
/// </summary>
public sealed class PeriodService(
    FinanceDbContext db,
    CompanyContext companies,
    ICurrentUser user,
    TimeProvider clock,
    TradeReports trade,
    FixedAssetReports assetReports,
    FixedAssetService assets)
{
    public async Task<List<FiscalYear>> ListFiscalYearsAsync(Guid companyId, CancellationToken ct)
    {
        await companies.EnsureExistsAsync(companyId, ct);
        return await db.FiscalYears.AsNoTracking()
            .Include(y => y.Periods.OrderBy(p => p.Number))
            .Where(y => y.CompanyId == companyId)
            .OrderBy(y => y.StartDate)
            .ToListAsync(ct);
    }

    public async Task<FiscalYear> CreateFiscalYearAsync(Guid companyId, CreateFiscalYearRequest request, CancellationToken ct)
    {
        await companies.EnsureExistsAsync(companyId, ct);
        var year = FiscalYear.Create(companyId, request.Name, request.StartDate, request.EndDate);

        var existing = await db.FiscalYears.AsNoTracking().Where(y => y.CompanyId == companyId).ToListAsync(ct);
        if (existing.Any(y => y.Name == year.Name))
            throw new ConflictException("duplicate_name", $"Fiscal year {year.Name} already exists.");
        if (existing.FirstOrDefault(y => y.Overlaps(year.StartDate, year.EndDate)) is { } clash)
            throw new ConflictException("overlapping_year", $"The dates overlap fiscal year {clash.Name}.");

        db.FiscalYears.Add(year);
        db.NumberSeries.Add(NumberSeries.Create(companyId, year.Id, NumberSeries.Journal, year.Name));
        await db.SaveChangesAsync(ct);
        return year;
    }

    /// <summary>
    /// Closes the period (the general ledger). Journals awaiting approval must be posted or returned first, and every
    /// sub-ledger still open must pass its checks; those are closed first, each with its own history entry.
    /// A posting already in progress holds a share lock on the period row, so the close waits for it.
    /// </summary>
    public async Task<AccountingPeriod> CloseAsync(Guid companyId, Guid periodId, string? reason, CancellationToken ct)
    {
        var period = await GetPeriodAsync(companyId, periodId, ct);
        if (period.Status == PeriodStatus.Closed)
            throw new DomainException("period_closed", $"Period {period.Name} is already closed.");
        var checklist = await ChecklistAsync(companyId, period, ct);
        if (checklist.PendingJournals > 0)
            throw new DomainException("pending_journals", $"{checklist.PendingJournals} journal(s) dated in {period.Name} are awaiting approval. Post or return them before closing.");
        Blocked(period, checklist.Subledgers);

        var now = clock.GetUtcNow();
        foreach (var open in checklist.Subledgers.Where(s => !s.Closed))
            db.PeriodStatusChanges.Add(period.CloseSubledger(open.Ledger, user.UserId, reason ?? "Closed with the period", now));
        db.PeriodStatusChanges.Add(period.Close(user.UserId, reason, now));
        await SaveAsync(ct);
        return period;
    }

    /// <summary>Closes one sub-ledger for the period. Its postings in the period stop; the general ledger stays open for adjustments.</summary>
    public async Task<AccountingPeriod> CloseSubledgerAsync(Guid companyId, Guid periodId, Subledger ledger, string? reason, CancellationToken ct)
    {
        var period = await GetPeriodAsync(companyId, periodId, ct);
        if (period.Status == PeriodStatus.Closed)
            throw new DomainException("period_closed", $"Period {period.Name} is closed.");
        if (!Subledgers.Each.Contains(ledger))
            throw new DomainException("validation", "Choose one sub-ledger: Receivables, Payables, Cash or FixedAssets.");
        if (!period.IsClosedFor(ledger))
            Blocked(period, [await StatusAsync(companyId, period, ledger, ct)]);

        db.PeriodStatusChanges.Add(period.CloseSubledger(ledger, user.UserId, reason, clock.GetUtcNow()));
        await SaveAsync(ct);
        return period;
    }

    public async Task<AccountingPeriod> ReopenSubledgerAsync(Guid companyId, Guid periodId, Subledger ledger, string? reason, CancellationToken ct)
    {
        var period = await GetPeriodAsync(companyId, periodId, ct);
        db.PeriodStatusChanges.Add(period.ReopenSubledger(ledger, user.UserId, reason ?? "", clock.GetUtcNow()));
        await SaveAsync(ct);
        return period;
    }

    /// <summary>The month-end checklist: what still stops each sub-ledger, and the period, from closing.</summary>
    public async Task<PeriodCloseChecklist> ChecklistAsync(Guid companyId, Guid periodId, CancellationToken ct) =>
        await ChecklistAsync(companyId, await GetPeriodAsync(companyId, periodId, ct), ct);

    /// <summary>The checks for every sub-ledger of the period still open. Year-end close runs these for the last period.</summary>
    public async Task<PeriodCloseChecklist> ChecklistAsync(Guid companyId, AccountingPeriod period, CancellationToken ct)
    {
        var pending = await db.JournalEntries.CountAsync(j =>
            j.CompanyId == companyId && j.Status == JournalStatus.Submitted &&
            j.EntryDate >= period.StartDate && j.EntryDate <= period.EndDate, ct);
        var ledgers = new List<SubledgerCloseStatus>();
        foreach (var ledger in Subledgers.Each)
            ledgers.Add(period.IsClosedFor(ledger)
                ? new SubledgerCloseStatus(ledger, ledger.Label(), true, [])
                : await StatusAsync(companyId, period, ledger, ct));
        return new PeriodCloseChecklist(period.Id, period.Name, period.Status, pending, ledgers);
    }

    /// <summary>Throws when any sub-ledger still open has problems, listing all of them.</summary>
    public static void Blocked(AccountingPeriod period, IEnumerable<SubledgerCloseStatus> ledgers)
    {
        var problems = ledgers.Where(l => !l.Closed).SelectMany(l => l.Problems.Select(p => $"{l.Label}: {p}")).ToList();
        if (problems.Count > 0)
            throw new DomainException("close_blocked", $"{period.Name} cannot close yet. " + string.Join(" ", problems));
    }

    private async Task<SubledgerCloseStatus> StatusAsync(Guid companyId, AccountingPeriod period, Subledger ledger, CancellationToken ct)
    {
        var problems = new List<string>();
        var (from, to) = (period.StartDate, period.EndDate);
        switch (ledger)
        {
            case Subledger.Receivables or Subledger.Payables:
            {
                var trading = ledger == Subledger.Receivables ? TradeLedger.Receivables : TradeLedger.Payables;
                var documents = await db.TradeDocuments.CountAsync(d => d.CompanyId == companyId && d.Ledger == trading
                    && d.Status == DocumentStatus.Submitted && d.Date >= from && d.Date <= to, ct);
                var settlements = await db.Settlements.CountAsync(s => s.CompanyId == companyId && s.Ledger == trading
                    && s.Status == DocumentStatus.Submitted && s.Date >= from && s.Date <= to, ct);
                if (documents + settlements > 0)
                    problems.Add($"{documents + settlements} document(s) dated in the period await approval.");
                var reconciliation = await trade.ReconcileAsync(companyId, trading, to, ct);
                foreach (var row in reconciliation.Rows.Where(r => r.Difference != 0))
                    problems.Add($"control account {row.AccountCode} differs from the open items by {row.Difference:N2} at {to:d MMM yyyy}.");
                break;
            }
            case Subledger.Cash:
            {
                // M-Pesa times are East Africa Time; a receipt belongs to the period of its local date.
                var start = new DateTimeOffset(from.ToDateTime(TimeOnly.MinValue), TimeSpan.FromHours(3)).ToUniversalTime();
                var end = new DateTimeOffset(to.AddDays(1).ToDateTime(TimeOnly.MinValue), TimeSpan.FromHours(3)).ToUniversalTime();
                var unposted = await db.MpesaTransactions.CountAsync(m => m.CompanyId == companyId && m.Status == MpesaStatus.Received
                    && m.TransTime >= start && m.TransTime < end, ct);
                if (unposted > 0)
                    problems.Add($"{unposted} M-Pesa payment(s) received in the period are not posted yet.");
                break;
            }
            case Subledger.FixedAssets:
            {
                for (var month = new DateOnly(from.Year, from.Month, 1); month <= to; month = month.AddMonths(1))
                {
                    var monthEnd = month.AddMonths(1).AddDays(-1);
                    if (monthEnd > to) break;
                    var due = await assets.PreviewDepreciationAsync(companyId, monthEnd, ct);
                    if (due.Total != 0)
                        problems.Add($"depreciation of {due.Total:N2} for {monthEnd:MMM yyyy} has not been run.");
                }
                var reconciliation = await assetReports.ReconcileAsync(companyId, to, ct);
                foreach (var row in reconciliation.Accounts.Where(a => a.Difference != 0))
                    problems.Add($"{row.Measure.ToLowerInvariant()} account {row.Code} differs from the register by {row.Difference:N2}.");
                break;
            }
        }
        return new SubledgerCloseStatus(ledger, ledger.Label(), false, problems);
    }

    public async Task<AccountingPeriod> ReopenAsync(Guid companyId, Guid periodId, string? reason, CancellationToken ct)
    {
        var period = await GetPeriodAsync(companyId, periodId, ct);
        db.PeriodStatusChanges.Add(period.Reopen(user.UserId, reason ?? "", clock.GetUtcNow()));
        await SaveAsync(ct);
        return period;
    }

    public async Task<List<PeriodStatusChange>> HistoryAsync(Guid companyId, Guid periodId, CancellationToken ct)
    {
        await GetPeriodAsync(companyId, periodId, ct);
        return await db.PeriodStatusChanges.AsNoTracking()
            .Where(c => c.PeriodId == periodId)
            // Sub-ledgers closed with the period share its timestamp; they are listed before it.
            .OrderBy(c => c.ChangedAt).ThenBy(c => c.Subledger == null).ThenBy(c => c.Subledger)
            .ToListAsync(ct);
    }

    private async Task<AccountingPeriod> GetPeriodAsync(Guid companyId, Guid periodId, CancellationToken ct) =>
        await db.AccountingPeriods.SingleOrDefaultAsync(p => p.Id == periodId && p.CompanyId == companyId, ct)
        ?? throw new NotFoundException("Period", periodId);

    private async Task SaveAsync(CancellationToken ct)
    {
        try
        {
            await db.SaveChangesAsync(ct);
        }
        catch (DbUpdateConcurrencyException)
        {
            throw new ConflictException("concurrent_change", "The period was changed by someone else. Reload and try again.");
        }
    }
}
