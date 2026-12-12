using Ecosys.Finance.Domain.Common;
using Ecosys.Finance.Domain.Group;
using Ecosys.Finance.Domain.Ledger;
using Ecosys.Finance.Domain.Setup;
using Ecosys.Finance.Infrastructure.Persistence;
using Ecosys.Finance.Infrastructure.Reporting;
using Ecosys.Finance.Infrastructure.Tenancy;
using Microsoft.EntityFrameworkCore;

namespace Ecosys.Finance.Infrastructure.Services.Group;

public sealed record ConsolidationGroupRequest(string Name, Guid ParentCompanyId, IReadOnlyList<ConsolidationMember> Members);

public sealed record ConsolidationAdjustmentRequest(DateOnly Date, string Description, IReadOnlyList<ConsolidationAdjustmentLine> Lines);

public sealed record ConsolidationMemberInfo(Guid CompanyId, string Code, string Name, string Currency, decimal OwnershipPercent,
    decimal ClosingRate, decimal AverageRate, decimal HistoricalRate);

/// <summary>Amounts are net debits (credits negative) in the group currency.</summary>
public sealed record ConsolidatedRow(string Code, string Name, AccountType Type, IReadOnlyList<decimal> Members, decimal Eliminations,
    decimal Adjustments, decimal Consolidated);

public sealed record ConsolidationSummary(decimal TotalAssets, decimal TotalLiabilities, decimal TotalEquity, decimal Revenue, decimal Expenses,
    decimal Profit, decimal ProfitAttributableToOwners, decimal ProfitAttributableToNci, decimal IntercompanyDifference, decimal Check);

public sealed record Consolidation(Guid GroupId, string GroupName, string Currency, DateOnly From, DateOnly To,
    IReadOnlyList<ConsolidationMemberInfo> Members, IReadOnlyList<ConsolidatedRow> Rows, ConsolidationSummary Summary, IReadOnlyList<string> Notes);

/// <summary>
/// Consolidated trial balance and summary statements for a group (IFRS 10), with foreign members translated under IAS 21:
/// assets and liabilities at the closing rate, income and expenses at the average rate for the period, share capital and
/// reserves at the historical rate; the difference goes to the foreign currency translation reserve. Intercompany
/// balances and intercompany income and expenses are eliminated, the parent's investment is eliminated against the
/// subsidiary's share capital and reserves (goodwill being the excess), and non-controlling interests are shown.
/// </summary>
public sealed class ConsolidationService(
    FinanceDbContext db,
    CompanyContext companies,
    FinancialStatements statements,
    JournalLineResolver resolver,
    ICurrentUser user,
    TimeProvider clock)
{
    public const string Goodwill = "GOODWILL";
    public const string Nci = "NCI";
    public const string NciProfit = "NCI-PL";
    public const string TranslationReserve = "FCTR";
    public const string IntercompanyDifference = "IC-DIFF";

    private static readonly Dictionary<string, (string Name, AccountType Type)> Virtual = new()
    {
        [Goodwill] = ("Goodwill", AccountType.Asset),
        [Nci] = ("Non-controlling interests", AccountType.Equity),
        [NciProfit] = ("Non-controlling interests' share of reserves and profit", AccountType.Equity),
        [TranslationReserve] = ("Foreign currency translation reserve", AccountType.Equity),
        [IntercompanyDifference] = ("Intercompany elimination difference", AccountType.Liability),
    };

    public async Task<List<ConsolidationGroup>> ListAsync(CancellationToken ct) =>
        await db.ConsolidationGroups.AsNoTracking().OrderBy(g => g.Name).ToListAsync(ct);

    public async Task<ConsolidationGroup> GetAsync(Guid id, CancellationToken ct) =>
        await db.ConsolidationGroups.SingleOrDefaultAsync(g => g.Id == id, ct) ?? throw new NotFoundException("Consolidation group", id);

    public async Task<ConsolidationGroup> CreateAsync(ConsolidationGroupRequest request, CancellationToken ct)
    {
        var parent = await companies.GetAsync(request.ParentCompanyId, ct);
        foreach (var m in request.Members) await companies.EnsureExistsAsync(m.CompanyId, ct);
        var group = ConsolidationGroup.Create(request.Name, parent.Id, parent.BaseCurrency, request.Members);
        db.ConsolidationGroups.Add(group);
        await db.SaveChangesAsync(ct);
        return group;
    }

    public async Task<ConsolidationGroup> UpdateAsync(Guid id, ConsolidationGroupRequest request, CancellationToken ct)
    {
        var group = await GetAsync(id, ct);
        if (request.ParentCompanyId != group.ParentCompanyId) throw new DomainException("validation", "The parent of a group cannot change; create a new group.");
        foreach (var m in request.Members) await companies.EnsureExistsAsync(m.CompanyId, ct);
        group.Update(request.Name, request.Members);
        await db.SaveChangesAsync(ct);
        return group;
    }

    public async Task<List<ConsolidationAdjustment>> AdjustmentsAsync(Guid groupId, CancellationToken ct)
    {
        await GetAsync(groupId, ct);
        return await db.ConsolidationAdjustments.AsNoTracking().Where(a => a.GroupId == groupId).OrderByDescending(a => a.Date).ToListAsync(ct);
    }

    public async Task<ConsolidationAdjustment> AddAdjustmentAsync(Guid groupId, ConsolidationAdjustmentRequest request, CancellationToken ct)
    {
        await GetAsync(groupId, ct);
        var adjustment = ConsolidationAdjustment.Create(groupId, request.Date, request.Description, request.Lines, user.UserId, clock.GetUtcNow());
        db.ConsolidationAdjustments.Add(adjustment);
        await db.SaveChangesAsync(ct);
        return adjustment;
    }

    public async Task DeleteAdjustmentAsync(Guid groupId, Guid id, CancellationToken ct)
    {
        var adjustment = await db.ConsolidationAdjustments.SingleOrDefaultAsync(a => a.Id == id && a.GroupId == groupId, ct)
            ?? throw new NotFoundException("Consolidation adjustment", id);
        db.ConsolidationAdjustments.Remove(adjustment);
        await db.SaveChangesAsync(ct);
    }

    private sealed record MemberData(ConsolidationMember Member, Company Company, ConsolidationMemberInfo Info, Dictionary<string, decimal> Amounts,
        Dictionary<string, (string Name, AccountType Type)> Accounts, string? RetainedEarningsCode, Dictionary<Guid, (string Code, AccountType Type)> ById);

    public async Task<Consolidation> ConsolidateAsync(Guid groupId, DateOnly from, DateOnly to, CancellationToken ct)
    {
        if (from > to) throw new DomainException("validation", "The start date must not be after the end date.");
        var group = await GetAsync(groupId, ct);
        var parent = await companies.GetAsync(group.ParentCompanyId, ct);
        var decimals = (await companies.CurrenciesAsync(parent, ct)).BaseDecimals;
        var notes = new List<string>();
        var members = new List<MemberData>();

        foreach (var member in group.Members)
        {
            var company = await companies.GetAsync(member.CompanyId, ct);
            var accounts = await db.Accounts.AsNoTracking().Where(a => a.CompanyId == company.Id).ToListAsync(ct);
            var byId = accounts.ToDictionary(a => a.Id, a => (a.Code, a.Type));
            var reCode = company.RetainedEarningsAccountId is { } re ? byId.GetValueOrDefault(re).Code : null;

            decimal closing = 1, average = 1, historical = 1;
            if (company.BaseCurrency != group.Currency)
            {
                closing = await resolver.ExchangeRateAsync(parent, company.BaseCurrency, to, ct);
                var rates = await db.ExchangeRates.AsNoTracking()
                    .Where(r => r.CompanyId == parent.Id && r.FromCurrency == company.BaseCurrency && r.ToCurrency == group.Currency && r.RateDate >= from && r.RateDate <= to)
                    .Select(r => r.Rate).ToListAsync(ct);
                average = rates.Count > 0 ? Math.Round(rates.Average(), 8) : closing;
                if (rates.Count == 0) notes.Add($"{company.Code}: no {company.BaseCurrency} rates in the period, so income and expenses use the closing rate.");
                historical = member.HistoricalRate ?? closing;
                if (member.HistoricalRate is null) notes.Add($"{company.Code}: no historical rate set, so share capital and reserves use the closing rate.");
            }

            var cumulative = await statements.BalancesAsync(company.Id, null, to, excludeClosing: false, ct);
            var period = await statements.BalancesAsync(company.Id, from, to, excludeClosing: true, ct);
            var amounts = new Dictionary<string, decimal>();
            void Add(string code, decimal value) => amounts[code] = amounts.GetValueOrDefault(code) + value;
            foreach (var (accountId, net) in cumulative)
            {
                if (!byId.TryGetValue(accountId, out var a)) continue;
                if (a.Type is AccountType.Revenue or AccountType.Expense)
                {
                    var inPeriod = period.GetValueOrDefault(accountId);
                    Add(a.Code, Money.Round(inPeriod * average, decimals));
                    // Earlier years' results not yet closed belong in retained earnings.
                    if (net != inPeriod) Add(reCode ?? TranslationReserve, Money.Round((net - inPeriod) * historical, decimals));
                }
                else
                {
                    Add(a.Code, Money.Round(net * (a.Type == AccountType.Equity ? historical : closing), decimals));
                }
            }
            // Period movements on income and expense accounts with no cumulative entry (cannot happen) are ignored.
            var translation = -amounts.Values.Sum();
            if (translation != 0) Add(TranslationReserve, translation);

            members.Add(new MemberData(member, company,
                new ConsolidationMemberInfo(company.Id, company.Code, company.Name, company.BaseCurrency, member.OwnershipPercent, closing, average, historical),
                amounts, accounts.GroupBy(a => a.Code).ToDictionary(g => g.Key, g => (g.First().Name, g.First().Type)), reCode, byId));
        }

        var eliminations = new Dictionary<string, decimal>();
        void Elim(string code, decimal value) => eliminations[code] = eliminations.GetValueOrDefault(code) + value;
        var ids = members.Select(m => m.Company.Id).ToHashSet();

        // 1. Intercompany balances between members.
        var links = await db.IntercompanyAccounts.AsNoTracking().Where(l => ids.Contains(l.CompanyId)).ToListAsync(ct);
        foreach (var m in members)
        {
            var mine = links.Where(l => l.CompanyId == m.Company.Id).GroupBy(l => l.AccountId);
            foreach (var account in mine)
            {
                if (!account.All(l => ids.Contains(l.CounterpartyCompanyId)))
                {
                    notes.Add($"{m.Company.Code}: account {m.ById[account.Key].Code} is also used for a company outside the group, so it is not eliminated.");
                    continue;
                }
                var code = m.ById[account.Key].Code;
                Elim(code, -m.Amounts.GetValueOrDefault(code));
            }
        }

        // 2. Intercompany income and expenses of the period.
        var transactions = await db.IntercompanyTransactions.AsNoTracking()
            .Where(t => ids.Contains(t.SourceCompanyId) && ids.Contains(t.TargetCompanyId) && t.Date >= from && t.Date <= to).ToListAsync(ct);
        foreach (var t in transactions)
        {
            foreach (var (companyId, lines) in new[] { (t.SourceCompanyId, t.SourceLines), (t.TargetCompanyId, t.TargetLines) })
            {
                var m = members.Single(x => x.Company.Id == companyId);
                foreach (var line in lines)
                {
                    if (!m.ById.TryGetValue(line.AccountId, out var a) || a.Type is not (AccountType.Revenue or AccountType.Expense)) continue;
                    Elim(a.Code, -Money.Round(line.Amount * m.Info.AverageRate, decimals));
                }
            }
        }
        var icDifference = -eliminations.Values.Sum();
        if (icDifference != 0) Elim(IntercompanyDifference, icDifference);

        // 3. The parent's investment against each subsidiary's share capital and reserves; non-controlling interests.
        var parentData = members[0];
        decimal nciProfit = 0;
        foreach (var m in members.Skip(1))
        {
            var own = m.Member.OwnershipPercent / 100m;
            var equityCodes = m.Amounts.Keys.Where(c => c != m.RetainedEarningsCode && c != TranslationReserve
                                                        && m.Accounts.TryGetValue(c, out var a) && a.Type == AccountType.Equity).ToList();
            var equity = -equityCodes.Sum(c => m.Amounts[c]);
            var profit = -m.Amounts.Where(x => m.Accounts.TryGetValue(x.Key, out var a) && a.Type is AccountType.Revenue or AccountType.Expense).Sum(x => x.Value);
            var reserves = -(m.Amounts.GetValueOrDefault(m.RetainedEarningsCode ?? "") + m.Amounts.GetValueOrDefault(TranslationReserve));

            if (m.Member.InvestmentAccountCode is { } invCode)
            {
                var investment = parentData.Amounts.GetValueOrDefault(invCode);
                Elim(invCode, -investment);
                foreach (var c in equityCodes) Elim(c, -m.Amounts[c]);
                Elim(Goodwill, investment - Money.Round(own * equity, decimals));
                Elim(Nci, -Money.Round((1 - own) * equity, decimals));
            }
            else if (own < 1)
            {
                notes.Add($"{m.Company.Code}: no investment account given, so its share capital is not eliminated; non-controlling interest covers reserves and profit only.");
            }

            if (own < 1)
            {
                var share = Money.Round((1 - own) * (reserves + profit), decimals);
                Elim(NciProfit, share);
                Elim(Nci, -share);
                nciProfit += Money.Round((1 - own) * profit, decimals);
            }
        }

        // 4. Group adjustments dated in the period.
        var adjustments = new Dictionary<string, decimal>();
        foreach (var adj in await db.ConsolidationAdjustments.AsNoTracking().Where(a => a.GroupId == groupId && a.Date >= from && a.Date <= to).ToListAsync(ct))
        foreach (var line in adj.Lines)
            adjustments[line.AccountCode] = adjustments.GetValueOrDefault(line.AccountCode) + line.Amount;

        var codes = members.SelectMany(m => m.Amounts.Keys).Concat(eliminations.Keys).Concat(adjustments.Keys).Distinct().OrderBy(c => c, StringComparer.Ordinal).ToList();
        var rows = new List<ConsolidatedRow>();
        foreach (var code in codes)
        {
            var (name, type) = Virtual.TryGetValue(code, out var v) ? v
                : members.Select(m => m.Accounts.TryGetValue(code, out var a) ? a : default).FirstOrDefault(a => a.Name is not null) is { Name: not null } found ? found
                : ($"Account {code}", AccountType.Asset);
            var memberAmounts = members.Select(m => m.Amounts.GetValueOrDefault(code)).ToList();
            var e = eliminations.GetValueOrDefault(code);
            var adj = adjustments.GetValueOrDefault(code);
            var total = memberAmounts.Sum() + e + adj;
            if (memberAmounts.All(x => x == 0) && e == 0 && adj == 0) continue;
            rows.Add(new ConsolidatedRow(code, name, type, memberAmounts, e, adj, total));
        }

        decimal Sum(params AccountType[] types) => rows.Where(r => types.Contains(r.Type)).Sum(r => r.Consolidated);
        var revenue = -Sum(AccountType.Revenue);
        var expenses = Sum(AccountType.Expense);
        var groupProfit = revenue - expenses;
        var summary = new ConsolidationSummary(Sum(AccountType.Asset), -Sum(AccountType.Liability), -Sum(AccountType.Equity), revenue, expenses,
            groupProfit, groupProfit - nciProfit, nciProfit, icDifference, rows.Sum(r => r.Consolidated));
        return new Consolidation(group.Id, group.Name, group.Currency, from, to, members.Select(m => m.Info).ToList(), rows, summary, notes);
    }
}
