using System.Net;
using Ecosys.Finance.Api.Auth;
using Ecosys.Finance.Api.Contracts;
using Ecosys.Finance.Domain.Journals;
using Ecosys.Finance.Infrastructure.Reporting;
using Ecosys.Finance.Infrastructure.Services;
using static Ecosys.Finance.IntegrationTests.Books;

namespace Ecosys.Finance.IntegrationTests;

public sealed class JournalWorkflowTests(FinanceApiFactory factory) : IClassFixture<FinanceApiFactory>
{
    private static readonly DateOnly July15 = new(2026, 7, 15);

    [Fact]
    public async Task Manual_journal_goes_from_draft_to_posted_with_maker_checker()
    {
        var books = await Create(factory);
        var draft = await books.Maker.Post<JournalResponse>(books.Url("/journals"),
            Journal(July15, "July rent", Dr(books.Rent, 85_000m), Cr(books.Cash, 85_000m)), HttpStatusCode.Created);
        Assert.Equal(JournalStatus.Draft, draft.Status);
        Assert.Null(draft.Number);

        var submitted = await books.Maker.Post<JournalResponse>(books.Url($"/journals/{draft.Id}/submit"), null);
        Assert.Equal(JournalStatus.Submitted, submitted.Status);

        var posted = await books.Checker.Post<JournalResponse>(books.Url($"/journals/{draft.Id}/post"), null);
        Assert.Equal(JournalStatus.Posted, posted.Status);
        Assert.Equal("JV-FY2026-000001", posted.Number);
        Assert.Equal(books.Period(7).Id, posted.PeriodId);
        Assert.Equal("maker@example.test", posted.CreatedBy);
        Assert.Equal("checker@example.test", posted.PostedBy);

        var tb = await books.Maker.Get<TrialBalance>(books.Url("/reports/trial-balance?asOf=2026-12-31"));
        Assert.True(tb.IsBalanced);
        Assert.Equal(85_000m, tb.Rows.Single(r => r.AccountId == books.Rent).Debit);
        Assert.Equal(85_000m, tb.Rows.Single(r => r.AccountId == books.Cash).Credit);
    }

    [Fact]
    public async Task Maker_cannot_approve_their_own_journal()
    {
        var books = await Create(factory);
        var draft = await books.Maker.Post<JournalResponse>(books.Url("/journals"),
            Journal(July15, "Rent", Dr(books.Rent, 100m), Cr(books.Cash, 100m)), HttpStatusCode.Created);
        await books.Maker.Post<JournalResponse>(books.Url($"/journals/{draft.Id}/submit"), null);

        var code = await books.Maker.Fails(HttpMethod.Post, books.Url($"/journals/{draft.Id}/post"), null, HttpStatusCode.UnprocessableEntity);
        Assert.Equal("segregation_of_duties", code);
    }

    [Fact]
    public async Task User_without_approve_permission_cannot_post()
    {
        var books = await Create(factory);
        var clerk = factory.ClientFor(books.TenantId, "clerk@example.test", Permissions.JournalsCreate, Permissions.LedgerView);
        var draft = await clerk.Post<JournalResponse>(books.Url("/journals"),
            Journal(July15, "Rent", Dr(books.Rent, 100m), Cr(books.Cash, 100m)), HttpStatusCode.Created);
        await clerk.Post<JournalResponse>(books.Url($"/journals/{draft.Id}/submit"), null);

        using var response = await clerk.PostAsync(books.Url($"/journals/{draft.Id}/post"), null);
        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
    }

    [Fact]
    public async Task Unbalanced_journal_cannot_be_submitted()
    {
        var books = await Create(factory);
        var draft = await books.Maker.Post<JournalResponse>(books.Url("/journals"),
            Journal(July15, "Rent", Dr(books.Rent, 100m), Cr(books.Cash, 99.99m)), HttpStatusCode.Created);

        var code = await books.Maker.Fails(HttpMethod.Post, books.Url($"/journals/{draft.Id}/submit"), null, HttpStatusCode.UnprocessableEntity);
        Assert.Equal("unbalanced", code);
    }

    [Fact]
    public async Task Draft_can_be_edited_and_returned_journal_edited_again()
    {
        var books = await Create(factory);
        var draft = await books.Maker.Post<JournalResponse>(books.Url("/journals"),
            Journal(July15, "Rent", Dr(books.Rent, 100m), Cr(books.Cash, 100m)), HttpStatusCode.Created);

        var edited = await books.Maker.Send<JournalResponse>(HttpMethod.Put, books.Url($"/journals/{draft.Id}"),
            Journal(July15, "Rent corrected", Dr(books.Rent, 250m), Cr(books.Cash, 250m)), HttpStatusCode.OK);
        Assert.Equal(250m, edited.TotalBaseDebit);
        Assert.Equal(2, edited.Lines.Count);

        await books.Maker.Post<JournalResponse>(books.Url($"/journals/{draft.Id}/submit"), null);
        var returned = await books.Checker.Post<JournalResponse>(books.Url($"/journals/{draft.Id}/return"), null);
        Assert.Equal(JournalStatus.Draft, returned.Status);

        var reloaded = await books.Maker.Get<JournalResponse>(books.Url($"/journals/{draft.Id}"));
        Assert.Equal("Rent corrected", reloaded.Description);
    }

    [Fact]
    public async Task Posted_journal_cannot_be_edited_or_deleted()
    {
        var books = await Create(factory);
        var posted = await books.PostManual(Journal(July15, "Rent", Dr(books.Rent, 100m), Cr(books.Cash, 100m)));

        Assert.Equal("not_draft", await books.Maker.Fails(HttpMethod.Put, books.Url($"/journals/{posted.Id}"),
            Journal(July15, "Changed", Dr(books.Rent, 1m), Cr(books.Cash, 1m)), HttpStatusCode.UnprocessableEntity));
        Assert.Equal("not_draft", await books.Maker.Fails(HttpMethod.Delete, books.Url($"/journals/{posted.Id}"), null, HttpStatusCode.UnprocessableEntity));
    }

    [Fact]
    public async Task Control_account_refuses_manual_journals()
    {
        var books = await Create(factory);
        var code = await books.Maker.Fails(HttpMethod.Post, books.Url("/journals"),
            Journal(July15, "Direct AR entry", Dr(books.Receivables, 100m), Cr(books.Sales, 100m)), HttpStatusCode.UnprocessableEntity);
        Assert.Equal("control_account", code);
    }

    [Fact]
    public async Task Journal_dated_outside_any_fiscal_year_is_refused_at_posting()
    {
        var books = await Create(factory);
        var draft = await books.Maker.Post<JournalResponse>(books.Url("/journals"),
            Journal(new DateOnly(2027, 1, 5), "Next year", Dr(books.Rent, 100m), Cr(books.Cash, 100m)), HttpStatusCode.Created);
        await books.Maker.Post<JournalResponse>(books.Url($"/journals/{draft.Id}/submit"), null);

        var code = await books.Checker.Fails(HttpMethod.Post, books.Url($"/journals/{draft.Id}/post"), null, HttpStatusCode.UnprocessableEntity);
        Assert.Equal("no_period", code);
    }

    [Fact]
    public async Task Reversal_cancels_the_original_and_cannot_be_repeated()
    {
        var books = await Create(factory);
        var original = await books.PostManual(Journal(July15, "Rent", Dr(books.Rent, 5_000m), Cr(books.Cash, 5_000m)));

        var reversal = await books.Checker.Post<JournalResponse>(books.Url($"/journals/{original.Id}/reverse"),
            new ReverseJournalRequest(new DateOnly(2026, 7, 31), "Paid from wrong account"), HttpStatusCode.Created);
        Assert.Equal(JournalType.Reversal, reversal.Type);
        Assert.Equal(original.Id, reversal.ReversesJournalId);
        Assert.Equal("JV-FY2026-000002", reversal.Number);

        var tb = await books.Maker.Get<TrialBalance>(books.Url("/reports/trial-balance?asOf=2026-12-31"));
        Assert.DoesNotContain(tb.Rows, r => r.Debit != 0 || r.Credit != 0);
        Assert.Contains(tb.Rows, r => r.AccountId == books.Rent && r.PeriodDebit == 5_000m && r.PeriodCredit == 5_000m);

        // With a start date, movements cover only that range; closing balances still cover all history.
        var lateJuly = await books.Maker.Get<TrialBalance>(books.Url("/reports/trial-balance?asOf=2026-07-31&from=2026-07-16"));
        var rent = lateJuly.Rows.Single(r => r.AccountId == books.Rent);
        Assert.Equal((0m, 5_000m, 0m, 0m), (rent.PeriodDebit, rent.PeriodCredit, rent.Debit, rent.Credit));
        var beforeReversal = await books.Maker.Get<TrialBalance>(books.Url("/reports/trial-balance?asOf=2026-07-30"));
        Assert.Equal(5_000m, beforeReversal.Rows.Single(r => r.AccountId == books.Rent).Debit);

        var again = await books.Checker.Fails(HttpMethod.Post, books.Url($"/journals/{original.Id}/reverse"),
            new ReverseJournalRequest(new DateOnly(2026, 7, 31), "Again"), HttpStatusCode.Conflict);
        Assert.Equal("already_reversed", again);
    }

    [Fact]
    public async Task Foreign_currency_line_uses_the_stored_rate_and_needs_one()
    {
        var books = await Create(factory);
        var noRate = await books.Maker.Fails(HttpMethod.Post, books.Url("/journals"),
            Journal(July15, "USD receipt", Dr(books.UsdBank, 1_000m, "USD"), Cr(books.Sales, 129_250m)), HttpStatusCode.UnprocessableEntity);
        Assert.Equal("no_exchange_rate", noRate);

        await books.Maker.Post<ExchangeRateResponse>(books.Url("/exchange-rates"),
            new CreateExchangeRateRequest("USD", new DateOnly(2026, 7, 1), 129.25m, "CBK"), HttpStatusCode.Created);
        await books.Maker.Post<ExchangeRateResponse>(books.Url("/exchange-rates"),
            new CreateExchangeRateRequest("USD", new DateOnly(2026, 7, 20), 130m, "CBK"), HttpStatusCode.Created);

        var posted = await books.PostManual(Journal(July15, "USD receipt", Dr(books.UsdBank, 1_000m, "USD"), Cr(books.Sales, 129_250m)));
        var usdLine = posted.Lines.Single(l => l.AccountId == books.UsdBank);
        Assert.Equal(129.25m, usdLine.ExchangeRate);
        Assert.Equal(129_250m, usdLine.BaseDebit);
        Assert.Equal(1_000m, usdLine.Debit);

        var ledger = await books.Maker.Get<AccountLedger>(books.Url($"/accounts/{books.UsdBank}/ledger?from=2026-07-01&to=2026-07-31"));
        Assert.Equal(129_250m, ledger.ClosingBalance);
        Assert.Equal(posted.Number, ledger.Lines.Single().JournalNumber);
    }

    [Fact]
    public async Task Account_ledger_pages_in_order_with_running_balances_across_pages()
    {
        var books = await Create(factory);
        await books.PostManual(Journal(new DateOnly(2026, 6, 30), "Before the range", Dr(books.Cash, 1_000m), Cr(books.Sales, 1_000m)));
        for (var day = 1; day <= 4; day++)
            await books.PostManual(Journal(new DateOnly(2026, 7, day), $"Sale {day}", Dr(books.Cash, day * 100m), Cr(books.Sales, day * 100m)));
        // Two lines on the account in one journal: paging must not split or repeat them.
        await books.PostManual(Journal(new DateOnly(2026, 7, 2), "Split", Dr(books.Cash, 10m), Dr(books.Cash, 20m), Cr(books.Sales, 30m)));
        await books.PostManual(Journal(new DateOnly(2026, 8, 1), "After the range", Dr(books.Cash, 5m), Cr(books.Sales, 5m)));

        var range = books.Url($"/accounts/{books.Cash}/ledger?from=2026-07-01&to=2026-07-31");
        var whole = await books.Maker.Get<AccountLedger>(range);
        Assert.Null(whole.NextCursor);
        Assert.Equal(6, whole.Lines.Count);
        Assert.Equal((1_000m, 2_030m), (whole.OpeningBalance, whole.ClosingBalance));

        var paged = new List<LedgerLine>();
        string? cursor = null;
        var pages = 0;
        do
        {
            var page = await books.Maker.Get<AccountLedger>(range + "&limit=2" + (cursor is null ? "" : $"&after={cursor}"));
            Assert.Equal((1_000m, 2_030m), (page.OpeningBalance, page.ClosingBalance));
            Assert.Equal(paged.Count == 0 ? 1_000m : paged[^1].RunningBalance, page.PageOpeningBalance);
            paged.AddRange(page.Lines);
            cursor = page.NextCursor;
            pages++;
        } while (cursor is not null);

        Assert.Equal(3, pages);
        Assert.Equal(whole.Lines.Select(l => (l.JournalNumber, l.BaseDebit, l.RunningBalance)), paged.Select(l => (l.JournalNumber, l.BaseDebit, l.RunningBalance)));
        Assert.Equal(2_030m, paged[^1].RunningBalance);

        Assert.Equal("validation", await books.Maker.Fails(HttpMethod.Get, range + "&after=not-a-cursor", null, HttpStatusCode.BadRequest));
        Assert.Equal("validation", await books.Maker.Fails(HttpMethod.Get, range + "&limit=0", null, HttpStatusCode.BadRequest));
    }

    [Fact]
    public async Task Conversion_rounding_posts_to_the_rounding_account()
    {
        var books = await Create(factory);
        // Three USD lines of 0.10 at 129.25 convert to 12.93 each (38.79); the 0.30 USD credit converts to 38.78.
        var posted = await books.PostManual(Journal(July15, "FX rounding",
            Dr(books.UsdBank, 0.10m, "USD", 129.25m),
            Dr(books.UsdBank, 0.10m, "USD", 129.25m),
            Dr(books.UsdBank, 0.10m, "USD", 129.25m),
            Cr(books.Sales, 38.78m)));

        Assert.Equal(posted.TotalBaseDebit, posted.TotalBaseCredit);
        var rounding = posted.Lines.Single(l => l.AccountId == books.Rounding);
        Assert.Equal(0.01m, rounding.BaseCredit);
    }

    [Fact]
    public async Task Journal_changes_are_in_the_audit_trail()
    {
        var books = await Create(factory);
        var posted = await books.PostManual(Journal(July15, "Rent", Dr(books.Rent, 100m), Cr(books.Cash, 100m)));

        var audit = await books.Maker.Get<List<AuditEntryResponse>>($"/api/v1/audit?entityType=JournalEntry&entityId={posted.Id}");
        Assert.Contains(audit, a => a.Action == "Added" && a.UserId == "maker@example.test");
        Assert.Contains(audit, a => a.Action == "Modified" && a.UserId == "checker@example.test" && a.Changes.Contains("\"Posted\""));
    }
}
