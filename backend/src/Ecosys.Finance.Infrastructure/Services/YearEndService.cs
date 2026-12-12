using Ecosys.Finance.Domain.Common;
using Ecosys.Finance.Domain.Journals;
using Ecosys.Finance.Domain.Ledger;
using Ecosys.Finance.Domain.Periods;
using Ecosys.Finance.Infrastructure.Persistence;
using Ecosys.Finance.Infrastructure.Reporting;
using Ecosys.Finance.Infrastructure.Tenancy;
using Microsoft.EntityFrameworkCore;

namespace Ecosys.Finance.Infrastructure.Services;

/// <summary>
/// Year-end close: a closing journal, dated the last day of the year, moves every revenue and expense
/// balance of the year to retained earnings. Then the last period and the year are closed.
/// Reopening reverses the closing journal.
/// </summary>
public sealed class YearEndService(
    FinanceDbContext db,
    CompanyContext companies,
    PostingEngine posting,
    FinancialStatements statements,
    PeriodService periods,
    ICurrentUser user,
    TimeProvider clock)
{
    public async Task<FiscalYear> CloseAsync(Guid companyId, Guid fiscalYearId, CancellationToken ct)
    {
        var company = await companies.GetAsync(companyId, ct);
        var year = await LoadAsync(companyId, fiscalYearId, ct);
        if (year.IsClosed) throw new DomainException("year_closed", $"Fiscal year {year.Name} is already closed.");
        var retained = company.RetainedEarningsAccountId
            ?? throw new DomainException("retained_earnings_missing", "Set the company's retained earnings account before closing a year.");

        var last = year.Periods.OrderBy(p => p.Number).Last();
        if (last.Status != PeriodStatus.Open)
            throw new DomainException("period_closed", $"Reopen {last.Name}: the closing journal is posted into the last period.");
        var pending = await db.JournalEntries.CountAsync(j => j.CompanyId == companyId && j.Status == JournalStatus.Submitted
            && j.EntryDate >= year.StartDate && j.EntryDate <= year.EndDate, ct);
        if (pending > 0)
            throw new DomainException("pending_journals", $"{pending} journal(s) in {year.Name} await approval.");
        // The last period closes with the year, so its sub-ledgers must be ready, as for any period close.
        PeriodService.Blocked(last, (await periods.ChecklistAsync(companyId, last, ct)).Subledgers);

        var balances = await statements.BalancesAsync(companyId, year.StartDate, year.EndDate, excludeClosing: true, ct);
        var profitAndLossAccounts = await db.Accounts.AsNoTracking()
            .Where(a => a.CompanyId == companyId && (a.Type == AccountType.Revenue || a.Type == AccountType.Expense))
            .Select(a => a.Id).ToListAsync(ct);

        var lines = balances
            .Where(b => b.Value != 0 && profitAndLossAccounts.Contains(b.Key))
            .Select(b => b.Value > 0
                ? new JournalLineSpec(b.Key, 0m, b.Value, company.BaseCurrency, 1m, Description: "Year-end close")
                : new JournalLineSpec(b.Key, -b.Value, 0m, company.BaseCurrency, 1m, Description: "Year-end close"))
            .ToList();

        await posting.ExecuteInTransactionAsync(async () =>
        {
            Guid? journalId = null;
            if (lines.Count > 0)
            {
                // Profit is a net credit on revenue and expense accounts; it lands as a credit to retained earnings.
                var profit = -balances.Where(b => profitAndLossAccounts.Contains(b.Key)).Sum(b => b.Value);
                lines.Add(profit >= 0
                    ? new JournalLineSpec(retained, 0m, profit, company.BaseCurrency, 1m, Description: $"Profit for {year.Name}")
                    : new JournalLineSpec(retained, -profit, 0m, company.BaseCurrency, 1m, Description: $"Loss for {year.Name}"));
                lines.RemoveAll(l => l.Debit == 0 && l.Credit == 0);

                var journal = await posting.PostDocumentAsync(company, new DocumentPosting(
                    "GL", $"Year-end close {year.Name}", $"gl:year-end:{year.Id}:{Guid.NewGuid()}",
                    year.EndDate, $"Year-end close {year.Name}", null, lines, JournalType.Closing), ct);
                journalId = journal.Id;
            }

            var now = clock.GetUtcNow();
            foreach (var ledger in Subledgers.Each.Where(l => !last.IsClosedFor(l)))
                db.PeriodStatusChanges.Add(last.CloseSubledger(ledger, user.UserId, $"Year-end close {year.Name}", now));
            db.PeriodStatusChanges.Add(last.Close(user.UserId, $"Year-end close {year.Name}", now));
            year.MarkClosed(journalId);
            await db.SaveChangesAsync(ct);
        }, ct);
        return year;
    }

    public async Task<FiscalYear> ReopenAsync(Guid companyId, Guid fiscalYearId, string? reason, CancellationToken ct)
    {
        var company = await companies.GetAsync(companyId, ct);
        var year = await LoadAsync(companyId, fiscalYearId, ct);
        if (!year.IsClosed) throw new DomainException("year_open", $"Fiscal year {year.Name} is not closed.");
        var why = string.IsNullOrWhiteSpace(reason) ? throw new DomainException("validation", "A reason for reopening is required.") : reason.Trim();

        var last = year.Periods.OrderBy(p => p.Number).Last();
        if (last.Status == PeriodStatus.Closed)
        {
            db.PeriodStatusChanges.Add(last.Reopen(user.UserId, why, clock.GetUtcNow()));
            await db.SaveChangesAsync(ct);
        }

        if (year.ClosingJournalId is { } closingId)
        {
            var closing = await db.JournalEntries.Include(j => j.Lines).SingleAsync(j => j.Id == closingId, ct);
            await posting.ReverseCoreAsync(company, closing, new ReverseJournalRequest(year.EndDate, why), ct);
        }

        year.MarkReopened();
        await db.SaveChangesAsync(ct);
        return year;
    }

    private async Task<FiscalYear> LoadAsync(Guid companyId, Guid fiscalYearId, CancellationToken ct) =>
        await db.FiscalYears.Include(y => y.Periods).SingleOrDefaultAsync(y => y.Id == fiscalYearId && y.CompanyId == companyId, ct)
        ?? throw new NotFoundException("Fiscal year", fiscalYearId);
}
