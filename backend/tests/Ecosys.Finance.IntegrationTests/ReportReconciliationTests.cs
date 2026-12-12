using System.Net;
using Ecosys.Finance.Api.Contracts;
using Ecosys.Finance.Domain.Ledger;
using Ecosys.Finance.Domain.Trade;
using Ecosys.Finance.Infrastructure.Reporting;
using Ecosys.Finance.Infrastructure.Services;
using Ecosys.Finance.Infrastructure.Services.Trade;
using Npgsql;
using static Ecosys.Finance.IntegrationTests.Books;
using static Ecosys.Finance.IntegrationTests.TradeBooks;

namespace Ecosys.Finance.IntegrationTests;

/// <summary>
/// Release tests 4 and 12 of the development plan: the trial balance agrees with the general ledger, and every report
/// reconciles to the posted journal lines and to the other reports. The books mix sales and purchases with VAT, a partial
/// receipt, a supplier payment, a foreign-currency bank, an asset with depreciation and a reversed journal, and are checked
/// mid-year, at year end, and again after the year is closed.
/// </summary>
public sealed class ReportReconciliationTests(FinanceApiFactory factory) : IClassFixture<FinanceApiFactory>
{
    private static readonly DateOnly YearStart = new(2026, 1, 1);

    [Fact]
    public async Task Trial_balance_ledgers_and_statements_reconcile_to_the_posted_lines()
    {
        var b = await TradeYear();

        await AssertReconciled(b, new DateOnly(2026, 3, 31));
        await AssertReconciled(b, new DateOnly(2026, 12, 31));

        // Closing the year moves profit to retained earnings; every report must still agree.
        await b.Checker.Post<FiscalYearResponse>(b.Url($"/fiscal-years/{b.Year.Id}/close"), null);
        var closed = await AssertReconciled(b, new DateOnly(2026, 12, 31), yearClosed: true);
        Assert.Equal(0m, closed.UnclosedProfit);
    }

    /// <summary>A year of ordinary trading, posted through the same endpoints the web app uses.</summary>
    private async Task<TemplateBooks> TradeYear()
    {
        var b = await TemplateBooks.Create(factory);
        var customer = await b.Customer("C100");
        var supplier = await b.Supplier("S100");

        await b.Post("capital", new DateOnly(2026, 1, 2), Dr(b.Account("1110"), 2_000_000m), Cr(b.Account("3100"), 2_000_000m));
        await b.Post("usd-in", new DateOnly(2026, 1, 5), Dr(b.Account("1120"), 5_000m, "USD", 129.50m), Cr(b.Account("4900"), 647_500m));
        await b.Post("loan", new DateOnly(2026, 1, 6), Dr(b.Account("1110"), 1_000_000m), Cr(b.Account("2500"), 1_000_000m));

        // Sales with VAT, part paid.
        var invoice = await b.Invoice(customer, new DateOnly(2026, 2, 10),
            Line(b.Account("4200"), 2, 150_000m, b.Tax("VAT16")), Line(b.Account("4100"), 10, 4_500m, b.Tax("VAT16")));
        await b.Invoice(customer, new DateOnly(2026, 3, 12), Line(b.Account("4200"), 1, 80_000m, b.Tax("VAT16")));
        await b.Receipt(customer, new DateOnly(2026, 3, 20), b.Account("1110"), null, (invoice.Id, 200_000m));

        // A bill with VAT, paid in full after approval.
        var bill = await b.Bill(supplier, new DateOnly(2026, 2, 14), "INV-778", Line(b.Account("6400"), 1, 120_000m, b.Tax("VAT16")));
        var payment = await b.Maker.Post<SettlementResponse>(b.Url("/payments"), new SettlementRequest(supplier.Id, new DateOnly(2026, 3, 1),
            b.Account("1110"), PaymentMethod.BankTransfer, null,
            Allocations: [new AllocationLineRequest(bill.Id, bill.Total)]), HttpStatusCode.Created);
        await b.Maker.Post<SettlementResponse>(b.Url($"/payments/{payment.Id}/submit"), null);
        await b.Checker.Post<SettlementResponse>(b.Url($"/payments/{payment.Id}/post"), null);

        // A vehicle and its depreciation, rent, a mis-posted journal and its reversal, loan interest.
        await b.Post("vehicle", new DateOnly(2026, 4, 1), Dr(b.Account("1510"), 1_800_000m), Cr(b.Account("1110"), 1_800_000m));
        for (var month = 4; month <= 12; month++)
            await b.Post($"dep-{month}", new DateOnly(2026, month, 28), Dr(b.Account("6600"), 37_500m), Cr(b.Account("1590"), 37_500m));
        await b.Post("rent", new DateOnly(2026, 5, 1), Dr(b.Account("6200"), 240_000m), Cr(b.Account("1110"), 240_000m));
        var wrong = await b.Post("wrong", new DateOnly(2026, 6, 3), Dr(b.Account("6700"), 18_250m), Cr(b.Account("1110"), 18_250m));
        await b.Checker.Post<JournalResponse>(b.Url($"/journals/{wrong.Id}/reverse"),
            new ReverseJournalRequest(new DateOnly(2026, 6, 4), "Posted to the wrong expense"), HttpStatusCode.Created);
        await b.Post("interest", new DateOnly(2026, 11, 30), Dr(b.Account("7100"), 96_000m), Cr(b.Account("1110"), 96_000m));
        await b.Post("usd-out", new DateOnly(2026, 12, 5), Dr(b.Account("6700"), 155_400m), Cr(b.Account("1120"), 1_200m, "USD", 129.50m));
        return b;
    }

    private async Task<BalanceSheet> AssertReconciled(TemplateBooks b, DateOnly asOf, bool yearClosed = false)
    {
        var tb = await b.Maker.Get<TrialBalance>(b.Url($"/reports/trial-balance?asOf={asOf:yyyy-MM-dd}&from={YearStart:yyyy-MM-dd}"));
        Assert.True(tb.IsBalanced, $"Trial balance at {asOf}: debits {tb.TotalDebit}, credits {tb.TotalCredit}");
        Assert.Equal(tb.Rows.Sum(r => r.PeriodDebit), tb.Rows.Sum(r => r.PeriodCredit));

        // Each account's trial balance figure is its ledger closing balance, and agrees with the journal lines in the database.
        var lines = await PostedNetByAccount(b, asOf);
        var net = tb.Rows.ToDictionary(r => r.AccountId, r => r.Debit - r.Credit);
        foreach (var account in b.Accounts.Values.Where(a => a.IsPostable))
        {
            var expected = net.GetValueOrDefault(account.Id);
            Assert.True(lines.GetValueOrDefault(account.Id) == expected,
                $"{account.Code} at {asOf}: trial balance {expected}, journal lines {lines.GetValueOrDefault(account.Id)}");

            var ledger = await b.Maker.Get<AccountLedger>(b.Url($"/accounts/{account.Id}/ledger?from={YearStart:yyyy-MM-dd}&to={asOf:yyyy-MM-dd}"));
            Assert.True(ledger.ClosingBalance == expected, $"{account.Code} at {asOf}: trial balance {expected}, ledger {ledger.ClosingBalance}");
            var running = ledger.OpeningBalance + ledger.Lines.Sum(l => l.BaseDebit - l.BaseCredit);
            Assert.Null(ledger.NextCursor);
            Assert.Equal(ledger.ClosingBalance, running);
            if (ledger.Lines.Count > 0)
                Assert.Equal(ledger.ClosingBalance, ledger.Lines[^1].RunningBalance);
        }
        Assert.Equal(lines.Keys.Where(id => lines[id] != 0).Order(), net.Keys.Where(id => net[id] != 0).Order());

        decimal NetOf(Func<AccountResponse, bool> pick) =>
            b.Accounts.Values.Where(pick).Sum(a => net.GetValueOrDefault(a.Id));

        // Balance sheet: every line is the account's balance; totals are the trial balance by type.
        var bs = await b.Maker.Get<BalanceSheet>(b.Url($"/reports/balance-sheet?asOf={asOf:yyyy-MM-dd}"));
        Assert.True(bs.IsBalanced, $"Balance sheet at {asOf}: assets {bs.TotalAssets}, liabilities and equity {bs.TotalLiabilities + bs.TotalEquity}");
        Assert.Equal(NetOf(a => a.Type == AccountType.Asset), bs.TotalAssets);
        Assert.Equal(-NetOf(a => a.Type == AccountType.Liability), bs.TotalLiabilities);
        var unclosed = -NetOf(a => a.Type is AccountType.Revenue or AccountType.Expense);
        Assert.Equal(unclosed, bs.UnclosedProfit);
        Assert.Equal(-NetOf(a => a.Type == AccountType.Equity) + unclosed, bs.TotalEquity);
        foreach (var line in bs.Assets.SelectMany(s => s.Lines))
            Assert.Equal(net.GetValueOrDefault(line.AccountId), line.Amount);
        foreach (var line in bs.Liabilities.Concat(bs.Equity).SelectMany(s => s.Lines))
            Assert.Equal(-net.GetValueOrDefault(line.AccountId), line.Amount);
        Assert.Equal(bs.Assets.Sum(s => s.Total), bs.TotalAssets);
        Assert.Equal(bs.Liabilities.Sum(s => s.Total), bs.TotalLiabilities);

        // Profit and loss for the year so far: the movement on revenue and expense accounts, before any closing journal.
        var pl = await b.Maker.Get<ProfitAndLoss>(b.Url($"/reports/profit-and-loss?from={YearStart:yyyy-MM-dd}&to={asOf:yyyy-MM-dd}"));
        var postedResult = -(await PostedNetByAccount(b, asOf, excludeClosing: true))
            .Where(kv => b.Accounts.Values.Single(a => a.Id == kv.Key).Type is AccountType.Revenue or AccountType.Expense)
            .Sum(kv => kv.Value);
        Assert.Equal(postedResult, pl.ProfitForPeriod);
        if (!yearClosed)
            Assert.Equal(bs.UnclosedProfit, pl.ProfitForPeriod);
        var revenue = pl.Sections.Where(s => s.Category is AccountCategory.Revenue or AccountCategory.OtherIncome).Sum(s => s.Total);
        var expenses = pl.Sections.Where(s => s.Category is not (AccountCategory.Revenue or AccountCategory.OtherIncome)).Sum(s => s.Total);
        Assert.Equal(pl.ProfitForPeriod, revenue - expenses);

        // Cash flow: closing cash is the cash and bank balance on the trial balance.
        var cf = await b.Maker.Get<CashFlowStatement>(b.Url($"/reports/cash-flow?from={YearStart:yyyy-MM-dd}&to={asOf:yyyy-MM-dd}"));
        Assert.True(cf.IsReconciled);
        Assert.Equal(NetOf(a => a.Category == AccountCategory.CashAndBank), cf.ClosingCash);
        Assert.Equal(0m, cf.OpeningCash);
        Assert.Equal(pl.ProfitForPeriod, cf.ProfitForPeriod);
        return bs;
    }

    /// <summary>Debit minus credit per account, straight from the posted journal lines, without the application's queries.</summary>
    private async Task<Dictionary<Guid, decimal>> PostedNetByAccount(TemplateBooks b, DateOnly asOf, bool excludeClosing = false)
    {
        await using var connection = new NpgsqlConnection(factory.AdminConnectionString);
        await connection.OpenAsync();
        await using var command = new NpgsqlCommand($"""
            SELECT l.account_id, SUM(l.base_debit - l.base_credit)
            FROM journal_lines l JOIN journal_entries j ON j.id = l.journal_entry_id
            WHERE j.company_id = @company AND j.status = 'Posted' AND j.entry_date <= @asOf
              {(excludeClosing ? "AND j.type <> 'Closing'" : "")}
            GROUP BY l.account_id
            """, connection);
        command.Parameters.AddWithValue("company", b.CompanyId);
        command.Parameters.AddWithValue("asOf", asOf);
        var result = new Dictionary<Guid, decimal>();
        await using var reader = await command.ExecuteReaderAsync();
        while (await reader.ReadAsync())
            result[reader.GetGuid(0)] = reader.GetDecimal(1);
        return result;
    }
}
