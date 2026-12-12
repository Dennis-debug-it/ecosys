using System.Net;
using Ecosys.Finance.Api.Contracts;
using Ecosys.Finance.Domain.Approvals;
using Ecosys.Finance.Domain.Ledger;
using Ecosys.Finance.Domain.Tax;
using Ecosys.Finance.Infrastructure.Reporting;
using Ecosys.Finance.Infrastructure.Services;
using static Ecosys.Finance.IntegrationTests.Books;

namespace Ecosys.Finance.IntegrationTests;

public sealed class StatementsAndYearEndTests(FinanceApiFactory factory) : IClassFixture<FinanceApiFactory>
{
    [Fact]
    public async Task Kenya_template_seeds_chart_taxes_and_default_accounts()
    {
        var books = await TemplateBooks.Create(factory);

        Assert.True(books.Accounts.Count >= 50);
        Assert.True(books.Accounts["1200"].IsControlAccount);
        Assert.Equal(AccountCategory.Receivables, books.Accounts["1200"].Category);
        Assert.Equal("USD", books.Accounts["1120"].CurrencyCode);
        Assert.Equal(books.Account("1200"), books.Company.ReceivablesAccountId);
        Assert.Equal(books.Account("2100"), books.Company.PayablesAccountId);
        Assert.Equal(books.Account("3200"), books.Company.RetainedEarningsAccountId);
        Assert.Equal(books.Account("6900"), books.Company.RoundingAccountId);

        var vat = books.Taxes["VAT16"];
        Assert.Equal((TaxKind.Vat, VatTreatment.Standard, 16m), (vat.Kind, vat.VatTreatment, vat.Rates.Single().RatePercent));
        Assert.Equal(books.Account("2200"), vat.SalesAccountId);
        Assert.Equal(books.Account("1230"), vat.PurchaseAccountId);
        Assert.Equal(2m, books.Taxes["WHVAT2"].Rates.Single().RatePercent);
    }

    [Fact]
    public async Task Tax_rate_change_is_a_new_effective_dated_rate()
    {
        var books = await TemplateBooks.Create(factory);
        var updated = await books.Maker.Post<TaxCodeResponse>(books.Url($"/tax-codes/{books.Tax("VAT16")}/rates"),
            new AddTaxRateRequest(new DateOnly(2027, 7, 1), 17m));

        Assert.Equal([16m, 17m], updated.Rates.Select(r => r.RatePercent));
    }

    [Fact]
    public async Task Profit_and_loss_and_balance_sheet_follow_the_postings()
    {
        var books = await TemplateBooks.Create(factory);
        var march = new DateOnly(2026, 3, 15);
        await books.Post("capital", march, Dr(books.Account("1110"), 500_000m), Cr(books.Account("3100"), 500_000m));
        await books.Post("sales", march, Dr(books.Account("1110"), 300_000m), Cr(books.Account("4200"), 300_000m));
        await books.Post("cogs", march, Dr(books.Account("5200"), 120_000m), Cr(books.Account("1110"), 120_000m));
        await books.Post("rent", march, Dr(books.Account("6200"), 50_000m), Cr(books.Account("1110"), 50_000m));
        await books.Post("interest", march, Dr(books.Account("7100"), 5_000m), Cr(books.Account("1110"), 5_000m));
        await books.Post("loan", march, Dr(books.Account("1110"), 200_000m), Cr(books.Account("2500"), 200_000m));

        var pl = await books.Maker.Get<ProfitAndLoss>(books.Url("/reports/profit-and-loss?from=2026-01-01&to=2026-12-31"));
        Assert.Equal(180_000m, pl.GrossProfit);
        Assert.Equal(130_000m, pl.OperatingProfit);
        Assert.Equal(125_000m, pl.ProfitBeforeTax);
        Assert.Equal(125_000m, pl.ProfitForPeriod);
        Assert.Equal(300_000m, pl.Sections.Single(s => s.Category == AccountCategory.Revenue).Total);

        var bs = await books.Maker.Get<BalanceSheet>(books.Url("/reports/balance-sheet?asOf=2026-12-31"));
        Assert.True(bs.IsBalanced);
        Assert.Equal(825_000m, bs.TotalAssets);
        Assert.Equal(200_000m, bs.TotalLiabilities);
        Assert.Equal(125_000m, bs.UnclosedProfit);
        Assert.Equal(625_000m, bs.TotalEquity);
    }

    [Fact]
    public async Task Year_end_close_moves_profit_to_retained_earnings_and_can_be_reopened()
    {
        var books = await TemplateBooks.Create(factory);
        await books.Post("sales", new DateOnly(2026, 6, 1), Dr(books.Account("1110"), 90_000m), Cr(books.Account("4100"), 90_000m));
        await books.Post("rent", new DateOnly(2026, 6, 2), Dr(books.Account("6200"), 30_000m), Cr(books.Account("1110"), 30_000m));

        var closed = await books.Checker.Post<FiscalYearResponse>(books.Url($"/fiscal-years/{books.Year.Id}/close"), null);
        Assert.True(closed.IsClosed);
        Assert.NotNull(closed.ClosingJournalId);
        Assert.Equal(Ecosys.Finance.Domain.Periods.PeriodStatus.Closed, closed.Periods.Single(p => p.Number == 12).Status);

        var tb = await books.Maker.Get<TrialBalance>(books.Url("/reports/trial-balance?asOf=2026-12-31"));
        Assert.Equal(60_000m, tb.Rows.Single(r => r.Code == "3200").Credit);
        Assert.DoesNotContain(tb.Rows, r => r.Code is "4100" or "6200" && (r.Debit != 0 || r.Credit != 0));

        // Performance for the year is unchanged by the closing journal.
        var pl = await books.Maker.Get<ProfitAndLoss>(books.Url("/reports/profit-and-loss?from=2026-01-01&to=2026-12-31"));
        Assert.Equal(60_000m, pl.ProfitForPeriod);
        var bs = await books.Maker.Get<BalanceSheet>(books.Url("/reports/balance-sheet?asOf=2026-12-31"));
        Assert.Equal(0m, bs.UnclosedProfit);
        Assert.True(bs.IsBalanced);

        await books.Checker.Fails(HttpMethod.Post, books.Url($"/fiscal-years/{books.Year.Id}/close"), null, HttpStatusCode.UnprocessableEntity);
        var reopened = await books.Checker.Post<FiscalYearResponse>(books.Url($"/fiscal-years/{books.Year.Id}/reopen"),
            new PeriodStatusRequest("Audit adjustment"));
        Assert.False(reopened.IsClosed);

        var afterReopen = await books.Maker.Get<BalanceSheet>(books.Url("/reports/balance-sheet?asOf=2026-12-31"));
        Assert.Equal(60_000m, afterReopen.UnclosedProfit);
        var plAfter = await books.Maker.Get<ProfitAndLoss>(books.Url("/reports/profit-and-loss?from=2026-01-01&to=2026-12-31"));
        Assert.Equal(60_000m, plAfter.ProfitForPeriod);
    }

    [Fact]
    public async Task Approval_limit_caps_what_an_approver_can_post()
    {
        var books = await TemplateBooks.Create(factory);
        await books.Maker.Send<ApprovalLimitResponse>(HttpMethod.Put, books.Url("/approval-limits"),
            new SetApprovalLimitRequest("checker@example.test", ApprovalDocumentType.ManualJournal, 1_000m), HttpStatusCode.OK);

        var draft = await books.Maker.Post<JournalResponse>(books.Url("/journals"),
            Journal(new DateOnly(2026, 4, 1), "Rent", Dr(books.Account("6200"), 5_000m), Cr(books.Account("1110"), 5_000m)), HttpStatusCode.Created);
        await books.Maker.Post<JournalResponse>(books.Url($"/journals/{draft.Id}/submit"), null);

        var code = await books.Checker.Fails(HttpMethod.Post, books.Url($"/journals/{draft.Id}/post"), null, HttpStatusCode.UnprocessableEntity);
        Assert.Equal("approval_limit", code);

        await books.Maker.Send<ApprovalLimitResponse>(HttpMethod.Put, books.Url("/approval-limits"),
            new SetApprovalLimitRequest("checker@example.test", ApprovalDocumentType.ManualJournal, 10_000m), HttpStatusCode.OK);
        var posted = await books.Checker.Post<JournalResponse>(books.Url($"/journals/{draft.Id}/post"), null);
        Assert.NotNull(posted.Number);
    }
}
