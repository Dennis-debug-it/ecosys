using Ecosys.Finance.Domain.Common;
using Ecosys.Finance.Domain.Journals;
using Ecosys.Finance.Domain.Ledger;
using Ecosys.Finance.Infrastructure.Persistence;
using Ecosys.Finance.Infrastructure.Services;
using Microsoft.EntityFrameworkCore;

namespace Ecosys.Finance.Infrastructure.Reporting;

public sealed record StatementLine(Guid AccountId, string Code, string Name, decimal Amount);

public sealed record StatementSection(AccountCategory Category, string Title, IReadOnlyList<StatementLine> Lines, decimal Total);

public sealed record Subtotal(string Title, decimal Amount);

/// <summary>Profit and loss by function of expense (IAS 1.103, IFRS for SMEs 5.11(b)). Amounts are positive as presented.</summary>
public sealed record ProfitAndLoss(
    Guid CompanyId,
    string Currency,
    DateOnly From,
    DateOnly To,
    IReadOnlyList<StatementSection> Sections,
    decimal GrossProfit,
    decimal OperatingProfit,
    decimal ProfitBeforeTax,
    decimal ProfitForPeriod);

/// <summary>Statement of financial position, current and non-current split (IAS 1.60).</summary>
public sealed record BalanceSheet(
    Guid CompanyId,
    string Currency,
    DateOnly AsOf,
    IReadOnlyList<StatementSection> Assets,
    IReadOnlyList<StatementSection> Liabilities,
    IReadOnlyList<StatementSection> Equity,
    decimal UnclosedProfit,
    decimal TotalAssets,
    decimal TotalLiabilities,
    decimal TotalEquity)
{
    public bool IsBalanced => TotalAssets == TotalLiabilities + TotalEquity;
}

public sealed record CashFlowLine(string Description, decimal Amount, Guid? AccountId = null, string? Code = null);

/// <summary>
/// Statement of cash flows, indirect method (IAS 7, IFRS for SMEs Section 7), built from the movement on every balance sheet
/// account. Profit is adjusted for non-cash items (depreciation and amortisation, unrealised exchange differences on cash)
/// and for working capital; non-current assets are investing; borrowings and equity are financing. Opening cash plus the
/// net change equals closing cash by construction, and IsReconciled confirms it against the ledger.
/// </summary>
public sealed record CashFlowStatement(
    Guid CompanyId,
    string Currency,
    DateOnly From,
    DateOnly To,
    decimal ProfitForPeriod,
    IReadOnlyList<CashFlowLine> Operating,
    decimal NetOperating,
    IReadOnlyList<CashFlowLine> Investing,
    decimal NetInvesting,
    IReadOnlyList<CashFlowLine> Financing,
    decimal NetFinancing,
    decimal ExchangeEffectOnCash,
    decimal NetChange,
    decimal OpeningCash,
    decimal ClosingCash)
{
    public bool IsReconciled => OpeningCash + NetChange == ClosingCash;
}

public sealed class FinancialStatements(FinanceDbContext db, CompanyContext companies)
{
    private static readonly (AccountCategory Category, string Title)[] ProfitAndLossOrder =
    [
        (AccountCategory.Revenue, "Revenue"),
        (AccountCategory.CostOfSales, "Cost of sales"),
        (AccountCategory.OtherIncome, "Other income"),
        (AccountCategory.OperatingExpense, "Operating expenses"),
        (AccountCategory.FinanceCost, "Finance costs"),
        (AccountCategory.IncomeTaxExpense, "Income tax expense"),
    ];

    private static readonly (AccountCategory Category, string Title)[] AssetOrder =
    [
        (AccountCategory.PropertyPlantEquipment, "Property, plant and equipment"),
        (AccountCategory.IntangibleAsset, "Intangible assets"),
        (AccountCategory.OtherNonCurrentAsset, "Other non-current assets"),
        (AccountCategory.Inventory, "Inventories"),
        (AccountCategory.Receivables, "Trade and other receivables"),
        (AccountCategory.OtherCurrentAsset, "Other current assets"),
        (AccountCategory.CashAndBank, "Cash and cash equivalents"),
    ];

    private static readonly (AccountCategory Category, string Title)[] LiabilityOrder =
    [
        (AccountCategory.Borrowings, "Borrowings"),
        (AccountCategory.OtherNonCurrentLiability, "Other non-current liabilities"),
        (AccountCategory.Payables, "Trade and other payables"),
        (AccountCategory.TaxLiability, "Tax liabilities"),
        (AccountCategory.OtherCurrentLiability, "Other current liabilities"),
    ];

    private static readonly (AccountCategory Category, string Title)[] EquityOrder =
    [
        (AccountCategory.ShareCapital, "Share capital"),
        (AccountCategory.RetainedEarnings, "Retained earnings"),
        (AccountCategory.OtherEquity, "Other equity"),
    ];

    /// <summary>The filter narrows it to a branch, cost centre, department or project.</summary>
    public async Task<ProfitAndLoss> ProfitAndLossAsync(Guid companyId, DateOnly from, DateOnly to, CancellationToken ct, LineFilter? filter = null)
    {
        var company = await companies.GetAsync(companyId, ct);
        if (from > to) throw new DomainException("validation", "The start date must not be after the end date.");

        // Year-end closing journals, and reversals of them, move profit to equity; they are not performance.
        var balances = await BalancesAsync(companyId, from, to, excludeClosing: true, ct, filter);
        var accounts = await AccountsAsync(companyId, balances.Keys, ct);

        var sections = ProfitAndLossOrder.Select(o =>
        {
            // Income is presented positive as a credit, expenses positive as a debit.
            var sign = o.Category.TypeOf() == AccountType.Revenue ? -1m : 1m;
            return Section(o.Category, o.Title, accounts, balances, sign);
        }).ToList();

        decimal T(AccountCategory c) => sections.Single(s => s.Category == c).Total;
        var gross = T(AccountCategory.Revenue) - T(AccountCategory.CostOfSales);
        var operating = gross + T(AccountCategory.OtherIncome) - T(AccountCategory.OperatingExpense);
        var beforeTax = operating - T(AccountCategory.FinanceCost);
        var profit = beforeTax - T(AccountCategory.IncomeTaxExpense);
        return new ProfitAndLoss(companyId, company.BaseCurrency, from, to, sections, gross, operating, beforeTax, profit);
    }

    public async Task<BalanceSheet> BalanceSheetAsync(Guid companyId, DateOnly asOf, CancellationToken ct)
    {
        var company = await companies.GetAsync(companyId, ct);
        var balances = await BalancesAsync(companyId, null, asOf, excludeClosing: false, ct);
        var accounts = await AccountsAsync(companyId, balances.Keys, ct);

        var assets = AssetOrder.Select(o => Section(o.Category, o.Title, accounts, balances, 1m)).ToList();
        var liabilities = LiabilityOrder.Select(o => Section(o.Category, o.Title, accounts, balances, -1m)).ToList();
        var equity = EquityOrder.Select(o => Section(o.Category, o.Title, accounts, balances, -1m)).ToList();

        // Revenue and expense balances not yet closed to retained earnings: the profit of open years.
        var unclosed = -balances.Where(b => accounts[b.Key].Type is AccountType.Revenue or AccountType.Expense).Sum(b => b.Value);

        var totalAssets = assets.Sum(s => s.Total);
        var totalLiabilities = liabilities.Sum(s => s.Total);
        var totalEquity = equity.Sum(s => s.Total) + unclosed;
        return new BalanceSheet(companyId, company.BaseCurrency, asOf, assets, liabilities, equity, unclosed, totalAssets, totalLiabilities, totalEquity);
    }

    public async Task<CashFlowStatement> CashFlowAsync(Guid companyId, DateOnly from, DateOnly to, CancellationToken ct)
    {
        var company = await companies.GetAsync(companyId, ct);
        if (from > to) throw new DomainException("validation", "The start date must not be after the end date.");

        var movements = await BalancesAsync(companyId, from, to, excludeClosing: true, ct);
        var closing = await BalancesAsync(companyId, null, to, excludeClosing: false, ct);
        var opening = await BalancesAsync(companyId, null, from.AddDays(-1), excludeClosing: false, ct);
        // Balances brought in from the previous system on the opening date are where the period starts, not cash flows in it.
        foreach (var (id, net) in await MigratedBalancesAsync(companyId, from, to, ct))
        {
            movements[id] = movements.GetValueOrDefault(id) - net;
            opening[id] = opening.GetValueOrDefault(id) + net;
        }
        var accounts = await AccountsAsync(companyId, movements.Keys.Union(closing.Keys).Union(opening.Keys), ct);

        bool Is(Guid id, params AccountCategory[] categories) => categories.Contains(accounts[id].Category);
        var cashIds = accounts.Keys.Where(id => Is(id, AccountCategory.CashAndBank)).ToHashSet();

        // Base-only revaluation lines on cash accounts: exchange differences that are not cash flows.
        var exchangeOnCash = await (
                from line in db.JournalLines
                where line.CompanyId == companyId && line.IsPosted && line.EntryDate >= @from && line.EntryDate <= to
                    && line.IsBaseOnly && cashIds.Contains(line.AccountId)
                select line.BaseDebit - line.BaseCredit)
            .SumAsync(ct);

        var profit = -movements.Where(m => accounts[m.Key].Type is AccountType.Revenue or AccountType.Expense).Sum(m => m.Value);

        // Contra accounts among non-current assets (accumulated depreciation, amortisation, impairment) carry credit balances.
        bool IsContra(Guid id) => Is(id, AccountCategory.PropertyPlantEquipment, AccountCategory.IntangibleAsset, AccountCategory.OtherNonCurrentAsset)
            && (closing.GetValueOrDefault(id) < 0 || (closing.GetValueOrDefault(id) == 0 && opening.GetValueOrDefault(id) < 0));
        decimal Effect(Guid id) => -movements.GetValueOrDefault(id);

        var operating = new List<CashFlowLine> { new("Profit for the period", profit) };
        var depreciation = movements.Keys.Where(IsContra).Sum(Effect);
        if (depreciation != 0) operating.Add(new("Depreciation, amortisation and impairment", depreciation));
        if (exchangeOnCash != 0) operating.Add(new("Unrealised exchange differences on cash", -exchangeOnCash));

        (AccountCategory Category, string Title)[] workingCapital =
        [
            (AccountCategory.Inventory, "(Increase) or decrease in inventories"),
            (AccountCategory.Receivables, "(Increase) or decrease in trade and other receivables"),
            (AccountCategory.OtherCurrentAsset, "(Increase) or decrease in other current assets"),
            (AccountCategory.Payables, "Increase or (decrease) in trade and other payables"),
            (AccountCategory.TaxLiability, "Increase or (decrease) in tax liabilities"),
            (AccountCategory.OtherCurrentLiability, "Increase or (decrease) in other current liabilities"),
        ];
        foreach (var (category, title) in workingCapital)
        {
            var amount = movements.Keys.Where(id => accounts[id].Category == category).Sum(Effect);
            if (amount != 0) operating.Add(new(title, amount));
        }

        static List<CashFlowLine> PerAccount(IEnumerable<Guid> ids, Dictionary<Guid, Account> accounts, Func<Guid, decimal> effect) => ids
            .Select(id => new CashFlowLine(accounts[id].Name, effect(id), id, accounts[id].Code))
            .Where(l => l.Amount != 0)
            .OrderBy(l => l.Code, StringComparer.Ordinal)
            .ToList();

        var investing = PerAccount(movements.Keys.Where(id => !IsContra(id)
            && Is(id, AccountCategory.PropertyPlantEquipment, AccountCategory.IntangibleAsset, AccountCategory.OtherNonCurrentAsset)), accounts, Effect);
        var financing = PerAccount(movements.Keys.Where(id => Is(id, AccountCategory.Borrowings, AccountCategory.OtherNonCurrentLiability,
            AccountCategory.ShareCapital, AccountCategory.RetainedEarnings, AccountCategory.OtherEquity)), accounts, Effect);

        var netOperating = operating.Sum(l => l.Amount);
        var netInvesting = investing.Sum(l => l.Amount);
        var netFinancing = financing.Sum(l => l.Amount);
        var openingCash = cashIds.Sum(id => opening.GetValueOrDefault(id));
        var closingCash = cashIds.Sum(id => closing.GetValueOrDefault(id));
        return new CashFlowStatement(companyId, company.BaseCurrency, from, to, profit, operating, netOperating, investing, netInvesting,
            financing, netFinancing, exchangeOnCash, netOperating + netInvesting + netFinancing + exchangeOnCash, openingCash, closingCash);
    }

    /// <summary>
    /// Net balance per account of the journals that brought balances in from a previous system and are dated in the range:
    /// the opening trial balance and the open invoices and bills migrated with it.
    /// </summary>
    private async Task<Dictionary<Guid, decimal>> MigratedBalancesAsync(Guid companyId, DateOnly from, DateOnly to, CancellationToken ct)
    {
        var openingKey = Services.Migration.ImportService.OpeningBalancesKey(companyId);
        var journalIds = db.JournalEntries.Where(j => j.CompanyId == companyId && j.IdempotencyKey == openingKey).Select(j => j.Id)
            .Concat(db.TradeDocuments.Where(d => d.CompanyId == companyId && d.ImportBatchId != null && d.JournalId != null).Select(d => d.JournalId!.Value));
        return await (
                from line in db.JournalLines
                where line.CompanyId == companyId && line.IsPosted && line.EntryDate >= @from && line.EntryDate <= to
                    && journalIds.Contains(line.JournalEntryId)
                group line by line.AccountId into g
                select new { AccountId = g.Key, Net = g.Sum(l => l.BaseDebit - l.BaseCredit) })
            .ToDictionaryAsync(x => x.AccountId, x => x.Net, ct);
    }

    /// <summary>Net base-currency balance (debit minus credit) per account over posted journals.</summary>
    internal async Task<Dictionary<Guid, decimal>> BalancesAsync(Guid companyId, DateOnly? from, DateOnly to, bool excludeClosing, CancellationToken ct,
        LineFilter? filter = null)
    {
        // Lines carry their journal's company, date, posted state and closing mark, so the totals come from one index
        // without joining each line to its journal.
        var lines = (await (filter ?? LineFilter.None).ResolveAsync(db, companyId, ct)).Apply(db.JournalLines)
            .Where(l => l.CompanyId == companyId && l.IsPosted && l.EntryDate <= to);
        if (from is { } start) lines = lines.Where(l => l.EntryDate >= start);
        if (excludeClosing) lines = lines.Where(l => !l.IsClosing);

        return await (
                from line in lines
                group line by line.AccountId into g
                select new { AccountId = g.Key, Net = g.Sum(l => l.BaseDebit - l.BaseCredit) })
            .ToDictionaryAsync(x => x.AccountId, x => x.Net, ct);
    }

    private async Task<Dictionary<Guid, Account>> AccountsAsync(Guid companyId, IEnumerable<Guid> ids, CancellationToken ct)
    {
        var list = ids.ToList();
        return await db.Accounts.AsNoTracking().Where(a => a.CompanyId == companyId && list.Contains(a.Id)).ToDictionaryAsync(a => a.Id, ct);
    }

    private static StatementSection Section(AccountCategory category, string title, Dictionary<Guid, Account> accounts, Dictionary<Guid, decimal> balances, decimal sign)
    {
        var lines = balances
            .Where(b => accounts[b.Key].Category == category && b.Value != 0)
            .Select(b => new StatementLine(b.Key, accounts[b.Key].Code, accounts[b.Key].Name, sign * b.Value))
            .OrderBy(l => l.Code, StringComparer.Ordinal)
            .ToList();
        return new StatementSection(category, title, lines, lines.Sum(l => l.Amount));
    }
}
