using Ecosys.Finance.Domain.Common;
using Ecosys.Finance.Domain.Group;
using Ecosys.Finance.Domain.Journals;
using Ecosys.Finance.Domain.Ledger;
using Ecosys.Finance.Domain.Setup;
using Ecosys.Finance.Infrastructure.Persistence;
using Ecosys.Finance.Infrastructure.Tenancy;
using Microsoft.EntityFrameworkCore;

namespace Ecosys.Finance.Infrastructure.Services.Group;

public sealed record IntercompanyAccountRequest(Guid CounterpartyCompanyId, Guid AccountId);

/// <summary>ExchangeRate: source base to target base; by default the target company's stored rate for the date.</summary>
public sealed record IntercompanyRequest(Guid TargetCompanyId, DateOnly Date, string Description, IReadOnlyList<IntercompanyLine> SourceLines,
    IReadOnlyList<IntercompanyLine> TargetLines, string? Reference = null, decimal? ExchangeRate = null);

public sealed record IntercompanyBalanceRow(Guid CompanyId, string CompanyCode, Guid CounterpartyId, string CounterpartyCode, string Currency,
    decimal Balance, string CounterpartyCurrency, decimal CounterpartyBalance, decimal? Rate, decimal? CounterpartyTranslated, decimal? Difference, string? Problem);

public sealed record IntercompanyReconciliation(DateOnly AsOf, IReadOnlyList<IntercompanyBalanceRow> Pairs, bool Reconciled);

public sealed class IntercompanyService(
    FinanceDbContext db,
    CompanyContext companies,
    PostingEngine posting,
    DocumentNumbering numbering,
    JournalLineResolver resolver,
    ICurrentUser user,
    TimeProvider clock)
{
    public const string SourceSystem = "IC";
    public const string NumberSeries = "IC";

    public async Task<List<IntercompanyAccount>> AccountsAsync(Guid companyId, CancellationToken ct)
    {
        await companies.EnsureExistsAsync(companyId, ct);
        return await db.IntercompanyAccounts.AsNoTracking().Where(a => a.CompanyId == companyId).ToListAsync(ct);
    }

    public async Task<IntercompanyAccount> SetAccountAsync(Guid companyId, IntercompanyAccountRequest request, CancellationToken ct)
    {
        await companies.EnsureExistsAsync(companyId, ct);
        await companies.EnsureExistsAsync(request.CounterpartyCompanyId, ct);
        var account = await db.Accounts.AsNoTracking().SingleOrDefaultAsync(a => a.Id == request.AccountId && a.CompanyId == companyId, ct)
            ?? throw new NotFoundException("Account", request.AccountId);
        if (account.Type is not (AccountType.Asset or AccountType.Liability) || !account.IsPostable || account.IsControlAccount)
            throw new DomainException("validation", "Use a postable asset or liability account, not a control account, for intercompany balances.");
        var existing = await db.IntercompanyAccounts.SingleOrDefaultAsync(a => a.CompanyId == companyId && a.CounterpartyCompanyId == request.CounterpartyCompanyId, ct);
        if (existing is null) db.IntercompanyAccounts.Add(existing = new IntercompanyAccount(companyId, request.CounterpartyCompanyId, request.AccountId));
        else existing.Change(request.AccountId);
        await db.SaveChangesAsync(ct);
        return existing;
    }

    public async Task<List<IntercompanyTransaction>> ListAsync(Guid companyId, CancellationToken ct)
    {
        await companies.EnsureExistsAsync(companyId, ct);
        return await db.IntercompanyTransactions.AsNoTracking().Where(t => t.SourceCompanyId == companyId || t.TargetCompanyId == companyId)
            .OrderByDescending(t => t.Date).ThenByDescending(t => t.CreatedAt).Take(500).ToListAsync(ct);
    }

    public async Task<IntercompanyTransaction> GetAsync(Guid companyId, Guid id, CancellationToken ct) =>
        await db.IntercompanyTransactions.AsNoTracking().SingleOrDefaultAsync(t => t.Id == id && (t.SourceCompanyId == companyId || t.TargetCompanyId == companyId), ct)
        ?? throw new NotFoundException("Intercompany transaction", id);

    /// <summary>Posts both sides in one database transaction: either both journals post or neither does.</summary>
    public async Task<IntercompanyTransaction> PostAsync(Guid companyId, IntercompanyRequest request, CancellationToken ct)
    {
        var source = await companies.GetAsync(companyId, ct);
        var target = await companies.GetAsync(request.TargetCompanyId, ct);
        var sourceDecimals = (await companies.CurrenciesAsync(source, ct)).BaseDecimals;
        var targetDecimals = (await companies.CurrenciesAsync(target, ct)).BaseDecimals;
        var sourceIc = await IcAccountAsync(source, target, ct);
        var targetIc = await IcAccountAsync(target, source, ct);
        var rate = request.ExchangeRate ?? await resolver.ExchangeRateAsync(target, source.BaseCurrency, request.Date, ct);
        var transaction = IntercompanyTransaction.Create(source.Id, target.Id, request.Date, request.Description, request.Reference,
            request.SourceLines, request.TargetLines, rate, sourceDecimals, targetDecimals, user.UserId, clock.GetUtcNow());

        await posting.ExecuteInTransactionAsync(async () =>
        {
            db.IntercompanyTransactions.Add(transaction);
            var number = await numbering.NextAsync(source.TenantId, source.Id, request.Date, NumberSeries, ct);
            var sourceJournal = await posting.PostDocumentAsync(source, new DocumentPosting(SourceSystem, number, $"ic:{transaction.Id}:source", request.Date,
                $"{number} with {target.Code}: {request.Description}", request.Reference ?? number,
                Lines(source, transaction.SourceLines, sourceIc, transaction.SourceAmount, $"{number} {target.Code}")), ct);
            var targetJournal = await posting.PostDocumentAsync(target, new DocumentPosting(SourceSystem, number, $"ic:{transaction.Id}:target", request.Date,
                $"{number} with {source.Code}: {request.Description}", request.Reference ?? number,
                Lines(target, transaction.TargetLines, targetIc, transaction.TargetAmount, $"{number} {source.Code}")), ct);
            transaction.MarkPosted(number, sourceJournal.Id, targetJournal.Id);
            await db.SaveChangesAsync(ct);
        }, ct);
        return transaction;
    }

    private static List<JournalLineSpec> Lines(Company company, IEnumerable<IntercompanyLine> lines, Guid icAccount, decimal icAmount, string text)
    {
        var specs = lines.Select(l => new JournalLineSpec(l.AccountId, Math.Max(l.Amount, 0), Math.Max(-l.Amount, 0), company.BaseCurrency, 1m, l.BranchId,
            l.Description ?? text, false, new LineDimensions(l.CostCentreId, l.DepartmentId, l.ProjectId))).ToList();
        specs.Add(new JournalLineSpec(icAccount, Math.Max(icAmount, 0), Math.Max(-icAmount, 0), company.BaseCurrency, 1m, null, text));
        return specs;
    }

    private async Task<Guid> IcAccountAsync(Company company, Company counterparty, CancellationToken ct) =>
        await db.IntercompanyAccounts.AsNoTracking().Where(a => a.CompanyId == company.Id && a.CounterpartyCompanyId == counterparty.Id)
            .Select(a => (Guid?)a.AccountId).SingleOrDefaultAsync(ct)
        ?? throw new DomainException("intercompany_account_missing", $"Set {company.Code}'s intercompany account for {counterparty.Code} first.");

    /// <summary>
    /// Each pair's balances: one company's receivable should equal the other's payable at the closing rate. A difference
    /// is a transaction posted on one side only, or exchange movement.
    /// </summary>
    public async Task<IntercompanyReconciliation> ReconcileAsync(DateOnly asOf, CancellationToken ct)
    {
        var links = await db.IntercompanyAccounts.AsNoTracking().ToListAsync(ct);
        var companyList = await db.Companies.AsNoTracking().ToDictionaryAsync(c => c.Id, ct);
        var accountIds = links.Select(l => l.AccountId).Distinct().ToList();
        var balances = await (
                from l in db.JournalLines
                join j in db.JournalEntries on l.JournalEntryId equals j.Id
                where j.Status == JournalStatus.Posted && j.EntryDate <= asOf && accountIds.Contains(l.AccountId)
                group l by l.AccountId into g
                select new { g.Key, Net = g.Sum(x => x.BaseDebit - x.BaseCredit) })
            .ToDictionaryAsync(x => x.Key, x => x.Net, ct);

        var rows = new List<IntercompanyBalanceRow>();
        foreach (var link in links.Where(l => l.CompanyId.CompareTo(l.CounterpartyCompanyId) < 0 || links.All(o => o.CompanyId != l.CounterpartyCompanyId || o.CounterpartyCompanyId != l.CompanyId)))
        {
            var a = companyList[link.CompanyId];
            var b = companyList[link.CounterpartyCompanyId];
            var mirror = links.SingleOrDefault(o => o.CompanyId == b.Id && o.CounterpartyCompanyId == a.Id);
            var balance = balances.GetValueOrDefault(link.AccountId);
            if (mirror is null)
            {
                rows.Add(new IntercompanyBalanceRow(a.Id, a.Code, b.Id, b.Code, a.BaseCurrency, balance, b.BaseCurrency, 0m, null, null, null,
                    $"{b.Code} has no intercompany account for {a.Code}."));
                continue;
            }
            var other = balances.GetValueOrDefault(mirror.AccountId);
            try
            {
                var rate = await resolver.ExchangeRateAsync(a, b.BaseCurrency, asOf, ct);
                var decimals = (await companies.CurrenciesAsync(a, ct)).BaseDecimals;
                var translated = Money.Round(other * rate, decimals);
                rows.Add(new IntercompanyBalanceRow(a.Id, a.Code, b.Id, b.Code, a.BaseCurrency, balance, b.BaseCurrency, other, rate, translated, balance + translated, null));
            }
            catch (DomainException ex)
            {
                rows.Add(new IntercompanyBalanceRow(a.Id, a.Code, b.Id, b.Code, a.BaseCurrency, balance, b.BaseCurrency, other, null, null, null, ex.Message));
            }
        }
        return new IntercompanyReconciliation(asOf, rows, rows.All(r => r.Difference == 0m));
    }
}
