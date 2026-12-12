using System.Net;
using Ecosys.Finance.Api.Auth;
using Ecosys.Finance.Api.Contracts;
using Ecosys.Finance.Api.Controllers;
using Ecosys.Finance.Domain.Banking;
using Ecosys.Finance.Domain.Group;
using Ecosys.Finance.Domain.Integration;
using Ecosys.Finance.Domain.Ledger;
using Ecosys.Finance.Infrastructure.Reporting;
using Ecosys.Finance.Infrastructure.Services;
using Ecosys.Finance.Infrastructure.Services.Banking;
using Ecosys.Finance.Infrastructure.Services.Group;
using Ecosys.Finance.Infrastructure.Services.Integration;
using static Ecosys.Finance.IntegrationTests.Books;

namespace Ecosys.Finance.IntegrationTests;

public sealed class EnterpriseTests(FinanceApiFactory factory) : IClassFixture<FinanceApiFactory>
{
    private static readonly DateOnly Mar2 = new(2026, 3, 2);

    private static async Task<AccountResponse> NewAccount(TemplateBooks b, string code, string name, AccountType type, string parent)
    {
        var account = await b.Maker.Post<AccountResponse>(b.Url("/accounts"), new CreateAccountRequest(code, name, type, b.Account(parent)), HttpStatusCode.Created);
        b.Accounts[code] = account;
        return account;
    }

    [Fact]
    public async Task Features_above_the_edition_are_refused_and_entitlements_list_what_is_included()
    {
        var b = await TemplateBooks.Create(factory);
        var essentials = factory.ClientFor(b.TenantId, "basic@example.test", Edition.Essentials, Permissions.All);
        var professional = factory.ClientFor(b.TenantId, "pro@example.test", Edition.Professional, Permissions.All);

        var basic = await essentials.Get<EntitlementsResponse>("/api/v1/entitlements");
        Assert.Equal(Edition.Essentials, basic.Edition);
        Assert.DoesNotContain("budgets", basic.Features);
        var pro = await professional.Get<EntitlementsResponse>("/api/v1/entitlements");
        Assert.Contains("budgets", pro.Features);
        Assert.DoesNotContain("consolidation", pro.Features);
        Assert.Contains("consolidation", (await b.Maker.Get<EntitlementsResponse>("/api/v1/entitlements")).Features);

        Assert.Equal("edition_required", await essentials.Fails(HttpMethod.Get, b.Url("/budgets"), null, HttpStatusCode.Forbidden));
        Assert.Equal("edition_required", await essentials.Fails(HttpMethod.Get, b.Url("/fixed-assets"), null, HttpStatusCode.Forbidden));
        Assert.Equal("edition_required", await professional.Fails(HttpMethod.Get, "/api/v1/consolidation-groups", null, HttpStatusCode.Forbidden));
        Assert.Equal("edition_required", await professional.Fails(HttpMethod.Get, b.Url("/intelligence/indicators?asOf=2026-03-31"), null, HttpStatusCode.Forbidden));
        // Reading dimensions stays open, so lines tagged earlier still display; Essentials still has the ledger.
        await essentials.Get<System.Text.Json.JsonElement>(b.Url("/dimensions"));
        await essentials.Get<System.Text.Json.JsonElement>(b.Url("/accounts"));
        await professional.Get<System.Text.Json.JsonElement>(b.Url("/budgets"));
    }

    private static object Event(string id, object payload, string type = "pos.sale") => new { source = "POS", eventId = id, eventType = type, payload };

    [Fact]
    public async Task Inbox_posts_events_once_holds_failures_for_mapping_and_retries()
    {
        var b = await TemplateBooks.Create(factory);
        var system = factory.ClientFor(b.TenantId, "pos-service", Permissions.PostingsSystem);
        var url = b.Url("/integration/events");
        var sale = new { date = "2026-03-02", description = "Till 1 day sales", lines = new object[]
        {
            new { accountCode = "1130", debit = 11_600m, credit = 0m },
            new { accountCode = "4100", debit = 0m, credit = 10_000m },
            new { accountCode = "2200", debit = 0m, credit = 1_600m },
        } };

        var posted = await system.Post<IntegrationEventResponse>(url, Event("Z-1", sale), HttpStatusCode.Accepted);
        Assert.Equal(IntegrationEventStatus.Posted, posted.Status);
        Assert.Equal("pos", posted.Source);
        Assert.NotNull(posted.JournalEntryId);
        Assert.Equal(11_600m, await b.Net("1130"));

        var again = await system.Post<IntegrationEventResponse>(url, Event("Z-1", sale), HttpStatusCode.OK);
        Assert.True(again.Duplicate);
        Assert.Equal(posted.Id, again.Id);
        Assert.Equal(11_600m, await b.Net("1130"));
        Assert.Equal("event_conflict", await system.Fails(HttpMethod.Post, url, Event("Z-1", new { date = "2026-03-03" }), HttpStatusCode.Conflict));

        // A source's own account key with no mapping waits in the inbox.
        var mapped = new { date = "2026-03-03", lines = new object[]
        {
            new { accountCode = "1130", debit = 5_000m, credit = 0m },
            new { account = "SALES-SERVICES", debit = 0m, credit = 5_000m, description = "Repairs" },
        } };
        var failed = await system.Post<IntegrationEventResponse>(url, Event("Z-2", mapped), HttpStatusCode.Accepted);
        Assert.Equal(IntegrationEventStatus.Failed, failed.Status);
        Assert.Equal("mapping_missing", failed.ErrorCode);
        Assert.Equal(1, failed.Attempts);
        Assert.NotNull(failed.NextAttemptAt);

        // The posting service cannot read the inbox; finance can.
        Assert.Equal(HttpStatusCode.Forbidden, (await system.GetAsync(url)).StatusCode);
        var summary = await b.Maker.Get<InboxSummary>(b.Url("/integration/summary"));
        Assert.Equal((0, 1, 1, 0), (summary.Pending, summary.Failed, summary.Posted, summary.Ignored));
        var detail = await b.Maker.Get<IntegrationEventResponse>(b.Url($"/integration/events/{failed.Id}"));
        Assert.Equal("2026-03-03", detail.Payload!.Value.GetProperty("date").GetString());

        await b.Maker.Put(b.Url("/integration/account-maps"), new AccountMapRequest("pos", "SALES-SERVICES", b.Account("4200")));
        var retried = await b.Maker.Post<IntegrationEventResponse>(b.Url($"/integration/events/{failed.Id}/retry"), null);
        Assert.Equal(IntegrationEventStatus.Posted, retried.Status);
        Assert.Equal(-5_000m, await b.Net("4200"));
        Assert.Equal("event_posted", await b.Maker.Fails(HttpMethod.Post, b.Url($"/integration/events/{failed.Id}/retry"), null, HttpStatusCode.UnprocessableEntity));

        // An unbalanced event fails; it can be ignored, and the ignored event is not retried by the schedule.
        var bad = await system.Post<IntegrationEventResponse>(url, Event("Z-3", new { date = "2026-03-04", lines = new object[]
        {
            new { accountCode = "1130", debit = 100m, credit = 0m }, new { accountCode = "4100", debit = 0m, credit = 90m },
        } }), HttpStatusCode.Accepted);
        Assert.Equal(IntegrationEventStatus.Failed, bad.Status);
        var ignored = await b.Maker.Post<IntegrationEventResponse>(b.Url($"/integration/events/{bad.Id}/ignore"), new IgnoreEventRequest("Till reset; re-sent as Z-4"));
        Assert.Equal(IntegrationEventStatus.Ignored, ignored.Status);
        Assert.Null(ignored.NextAttemptAt);

        // An event with no lines (an informational event) is recorded, with nothing to post.
        var info = await system.Post<IntegrationEventResponse>(url, Event("Z-5", new { description = "Till opened" }, "pos.opened"), HttpStatusCode.Accepted);
        Assert.Equal(IntegrationEventStatus.Ignored, info.Status);
        Assert.Null(info.JournalEntryId);
        Assert.Null(info.IgnoredBy);

        var ignoredList = await b.Maker.Get<List<IntegrationEventResponse>>(b.Url("/integration/events?status=Ignored"));
        Assert.Equal(["Z-3", "Z-5"], ignoredList.Select(e => e.EventId).Order());
        Assert.Empty(await b.Maker.Get<List<IntegrationEventResponse>>(b.Url("/integration/events?status=Failed")));
    }

    private async Task<(TemplateBooks Parent, TemplateBooks Sub)> Group()
    {
        var parent = await TemplateBooks.Create(factory, "HOLD");
        var sub = await TemplateBooks.Create(factory, "SUB1", parent.TenantId);
        var dueFrom = await NewAccount(parent, "1250", "Due from group companies", AccountType.Asset, "1000");
        var dueTo = await NewAccount(sub, "2600", "Due to group companies", AccountType.Liability, "2000");
        await parent.Maker.Put(parent.Url("/intercompany/accounts"), new IntercompanyAccountRequest(sub.CompanyId, dueFrom.Id));
        await sub.Maker.Put(sub.Url("/intercompany/accounts"), new IntercompanyAccountRequest(parent.CompanyId, dueTo.Id));
        return (parent, sub);
    }

    [Fact]
    public async Task Intercompany_posts_both_sides_at_once_and_reconciles()
    {
        var (parent, sub) = await Group();
        var url = parent.Url("/intercompany/transactions");
        var fee = new IntercompanyRequest(sub.CompanyId, Mar2, "March management fee",
            [new IntercompanyLine(parent.Account("4200"), -100_000m)], [new IntercompanyLine(sub.Account("6400"), 100_000m, "Management fee")]);

        Assert.Equal("intercompany_mismatch", await parent.Maker.Fails(HttpMethod.Post, url, fee with
        {
            TargetLines = [new IntercompanyLine(sub.Account("6400"), 90_000m)],
        }, HttpStatusCode.UnprocessableEntity));

        var posted = await parent.Maker.Post<IntercompanyResponse>(url, fee, HttpStatusCode.Created);
        Assert.StartsWith("IC-", posted.Number);
        Assert.Equal((100_000m, -100_000m), (posted.SourceAmount, posted.TargetAmount));
        Assert.Equal(100_000m, await parent.Net("1250"));
        Assert.Equal(-100_000m, await parent.Net("4200"));
        Assert.Equal(-100_000m, await sub.Net("2600"));
        Assert.Equal(100_000m, await sub.Net("6400"));
        Assert.Single(await sub.Maker.Get<List<IntercompanyResponse>>(sub.Url("/intercompany/transactions")));

        var rec = await parent.Maker.Get<IntercompanyReconciliation>("/api/v1/intercompany/reconciliation?asOf=2026-03-31");
        var pair = Assert.Single(rec.Pairs);
        Assert.Equal(0m, pair.Difference);
        Assert.True(rec.Reconciled);

        // A posting made on one side only shows as a difference.
        await sub.Post("one-sided", Mar2, Dr(sub.Account("6400"), 5_000m), Cr(sub.Account("2600"), 5_000m));
        rec = await parent.Maker.Get<IntercompanyReconciliation>("/api/v1/intercompany/reconciliation?asOf=2026-03-31");
        Assert.False(rec.Reconciled);
        Assert.Equal(5_000m, Math.Abs(Assert.Single(rec.Pairs).Difference!.Value));

        // Another tenant sees none of it.
        var outsider = await TemplateBooks.Create(factory);
        Assert.Empty((await outsider.Maker.Get<IntercompanyReconciliation>("/api/v1/intercompany/reconciliation?asOf=2026-03-31")).Pairs);
        Assert.Equal(HttpStatusCode.NotFound, (await outsider.Maker.GetAsync(parent.Url("/intercompany/transactions"))).StatusCode);
    }

    [Fact]
    public async Task Consolidation_eliminates_intercompany_and_investment_and_shows_minority_interests()
    {
        var (parent, sub) = await Group();
        await NewAccount(parent, "1600", "Investment in subsidiaries", AccountType.Asset, "1000");
        await parent.Post("capital", new DateOnly(2026, 1, 2), Dr(parent.Account("1110"), 2_000_000m), Cr(parent.Account("3100"), 2_000_000m));
        await parent.Post("invest", new DateOnly(2026, 1, 3), Dr(parent.Account("1600"), 900_000m), Cr(parent.Account("1110"), 900_000m));
        await sub.Post("sub-capital", new DateOnly(2026, 1, 3), Dr(sub.Account("1110"), 1_000_000m), Cr(sub.Account("3100"), 1_000_000m));
        await parent.Post("sales", Mar2, Dr(parent.Account("1110"), 300_000m), Cr(parent.Account("4200"), 300_000m));
        await sub.Post("sub-sales", Mar2, Dr(sub.Account("1110"), 500_000m), Cr(sub.Account("4200"), 500_000m));
        await parent.Maker.Post<IntercompanyResponse>(parent.Url("/intercompany/transactions"), new IntercompanyRequest(sub.CompanyId, Mar2, "Management fee",
            [new IntercompanyLine(parent.Account("4200"), -100_000m)], [new IntercompanyLine(sub.Account("6400"), 100_000m)]), HttpStatusCode.Created);

        var group = await parent.Maker.Post<ConsolidationGroupResponse>("/api/v1/consolidation-groups", new ConsolidationGroupRequest("Savanna Group",
            parent.CompanyId, [new ConsolidationMember(sub.CompanyId, 80m, InvestmentAccountCode: "1600")]), HttpStatusCode.Created);
        Assert.Equal([parent.CompanyId, sub.CompanyId], group.Members.Select(m => m.CompanyId));
        Assert.Equal(HttpStatusCode.Forbidden, (await factory.ClientFor(parent.TenantId, "viewer@example.test", Permissions.LedgerView)
            .PostAsync("/api/v1/consolidation-groups", null)).StatusCode);

        var c = await parent.Maker.Get<Consolidation>($"/api/v1/consolidation-groups/{group.Id}/consolidation?from=2026-01-01&to=2026-12-31");
        decimal Row(string code) => c.Rows.SingleOrDefault(r => r.Code == code)?.Consolidated ?? 0m;
        Assert.Equal(0m, c.Summary.Check);
        Assert.Equal(0m, c.Summary.IntercompanyDifference);
        Assert.Equal(0m, Row("1250"));
        Assert.Equal(0m, Row("2600"));
        Assert.Equal(0m, Row("1600"));
        Assert.Equal(0m, Row("6400"));
        Assert.Equal(-800_000m, Row("4200"));
        Assert.Equal(-2_000_000m, Row("3100"));
        Assert.Equal(100_000m, Row(ConsolidationService.Goodwill));
        Assert.Equal(-280_000m, Row(ConsolidationService.Nci));
        Assert.Equal(2_900_000m + 100_000m, c.Summary.TotalAssets);
        Assert.Equal(800_000m, c.Summary.Profit);
        Assert.Equal(80_000m, c.Summary.ProfitAttributableToNci);
        Assert.Equal(720_000m, c.Summary.ProfitAttributableToOwners);

        // A group-only adjustment, such as a provision booked only in the group accounts.
        Assert.Equal("unbalanced", await parent.Maker.Fails(HttpMethod.Post, $"/api/v1/consolidation-groups/{group.Id}/adjustments",
            new ConsolidationAdjustmentRequest(new DateOnly(2026, 12, 31), "Bad", [new("6400", 10m), new("2300", -9m)]), HttpStatusCode.UnprocessableEntity));
        await parent.Maker.Post<ConsolidationAdjustmentResponse>($"/api/v1/consolidation-groups/{group.Id}/adjustments",
            new ConsolidationAdjustmentRequest(new DateOnly(2026, 12, 31), "Group audit fee accrual", [new("6400", 20_000m), new("2300", -20_000m)]),
            HttpStatusCode.Created);
        c = await parent.Maker.Get<Consolidation>($"/api/v1/consolidation-groups/{group.Id}/consolidation?from=2026-01-01&to=2026-12-31");
        Assert.Equal(780_000m, c.Summary.Profit);
        Assert.Equal(0m, c.Summary.Check);
    }

    [Fact]
    public async Task Consolidation_translates_a_foreign_subsidiary_and_puts_the_difference_in_the_translation_reserve()
    {
        var parent = await TemplateBooks.Create(factory, "HOLD");
        var company = await parent.Maker.Post<CompanyResponse>("/api/v1/companies",
            new CreateCompanyRequest("UGUS", "Savanna Uganda (USD books)", "USD", null), HttpStatusCode.Created);
        var subUrl = $"/api/v1/companies/{company.Id}";
        await parent.Maker.Post<FiscalYearResponse>($"{subUrl}/fiscal-years",
            new CreateFiscalYearRequest("FY2026", new DateOnly(2026, 1, 1), new DateOnly(2026, 12, 31)), HttpStatusCode.Created);
        var accounts = new Dictionary<string, Guid>();
        foreach (var (code, type) in new[] { ("1120", AccountType.Asset), ("3100", AccountType.Equity), ("4200", AccountType.Revenue) })
            accounts[code] = (await parent.Maker.Post<AccountResponse>($"{subUrl}/accounts", new CreateAccountRequest(code, $"Account {code}", type, null),
                HttpStatusCode.Created)).Id;
        async Task Post(string key, DateOnly date, params JournalLineRequest[] lines) =>
            await parent.Maker.Post<JournalResponse>($"{subUrl}/postings", new SystemPostingRequest(key, "Test", key, date, key, null, lines), HttpStatusCode.Created);
        await Post("capital", new DateOnly(2026, 1, 5), Dr(accounts["1120"], 10_000m), Cr(accounts["3100"], 10_000m));
        await Post("sales", new DateOnly(2026, 6, 1), Dr(accounts["1120"], 1_000m), Cr(accounts["4200"], 1_000m));
        foreach (var (date, rate) in new[] { (new DateOnly(2026, 3, 1), 130m), (new DateOnly(2026, 12, 31), 128m) })
            await parent.Maker.Post<ExchangeRateResponse>(parent.Url("/exchange-rates"), new CreateExchangeRateRequest("USD", date, rate, "CBK"), HttpStatusCode.Created);

        var group = await parent.Maker.Post<ConsolidationGroupResponse>("/api/v1/consolidation-groups", new ConsolidationGroupRequest("East Africa",
            parent.CompanyId, [new ConsolidationMember(company.Id, HistoricalRate: 120m)]), HttpStatusCode.Created);
        var c = await parent.Maker.Get<Consolidation>($"/api/v1/consolidation-groups/{group.Id}/consolidation?from=2026-01-01&to=2026-12-31");
        var info = c.Members.Single(m => m.CompanyId == company.Id);
        Assert.Equal((128m, 129m, 120m), (info.ClosingRate, info.AverageRate, info.HistoricalRate));
        decimal Row(string code) => c.Rows.SingleOrDefault(r => r.Code == code)?.Consolidated ?? 0m;
        Assert.Equal(1_408_000m, Row("1120"));       // USD 11,000 at the closing rate
        Assert.Equal(-129_000m, Row("4200"));        // USD 1,000 at the average rate
        Assert.Equal(-1_200_000m, Row("3100"));      // USD 10,000 at the historical rate
        Assert.Equal(-79_000m, Row(ConsolidationService.TranslationReserve));
        Assert.Equal(0m, c.Summary.Check);
        Assert.Empty(c.Notes);
    }

    [Fact]
    public async Task Intelligence_flags_anomalies_forecasts_cash_and_reports_indicators()
    {
        var b = await TemplateBooks.Create(factory);
        await b.Maker.Post<BankAccountResponse>(b.Url("/bank-accounts"),
            new CreateBankAccountRequest("KCB", "KCB current", BankAccountKind.Bank, b.Account("1110")), HttpStatusCode.Created);
        await b.Post("capital", new DateOnly(2026, 1, 2), Dr(b.Account("1110"), 1_000_000m), Cr(b.Account("3100"), 1_000_000m));

        // A round manual journal dated on a Saturday.
        var draft = await b.Maker.Post<JournalResponse>(b.Url("/journals"),
            Journal(new DateOnly(2026, 3, 7), "Consultancy", Dr(b.Account("6400"), 200_000m), Cr(b.Account("1110"), 200_000m)), HttpStatusCode.Created);
        await b.Maker.Post<JournalResponse>(b.Url($"/journals/{draft.Id}/submit"), null);
        await b.Checker.Post<JournalResponse>(b.Url($"/journals/{draft.Id}/post"), null);

        // The same bill amount from one supplier three days apart.
        var supplier = await b.Supplier("LANDLORD");
        await b.Bill(supplier, Mar2, "R-101", TradeBooks.Line(b.Account("6200"), 1, 50_000m));
        await b.Bill(supplier, new DateOnly(2026, 3, 5), "R-102", TradeBooks.Line(b.Account("6200"), 1, 50_000m));
        var customer = await b.Customer("ACME");
        await b.Invoice(customer, new DateOnly(2026, 3, 20), TradeBooks.Line(b.Account("4200"), 1, 100_000m));

        var anomalies = await b.Maker.Get<AnomalyReport>(b.Url("/intelligence/anomalies?from=2026-03-01&to=2026-03-31"));
        Assert.Contains(anomalies.Findings, f => f.Kind == "duplicate-bill" && f.Amount == 50_000m);
        Assert.Contains(anomalies.Findings, f => f.Kind == "weekend-journal" && f.EntityId == draft.Id);
        Assert.Contains(anomalies.Findings, f => f.Kind == "round-amount" && f.Amount == 200_000m);
        Assert.Null(anomalies.Benford.Mad);
        Assert.Equal(9, anomalies.Benford.Expected.Count);

        var forecast = await b.Maker.Get<CashForecast>(b.Url("/intelligence/cash-forecast?asOf=2026-03-31"));
        Assert.Equal(800_000m, forecast.OpeningCash);
        Assert.Equal(13, forecast.Weeks.Count);
        var week1 = forecast.Weeks[0];
        Assert.Equal((new DateOnly(2026, 4, 1), 100_000m, 700_000m), (week1.Start, week1.Payments, week1.Closing));
        Assert.Equal(100_000m, forecast.Weeks[2].Receipts); // due 19 April
        Assert.Equal(800_000m, forecast.Weeks[^1].Closing);
        Assert.Equal(700_000m, forecast.LowestBalance);
        Assert.Null(forecast.FirstShortfallWeek);

        var kpi = await b.Maker.Get<KeyIndicators>(b.Url("/intelligence/indicators?asOf=2026-03-31"));
        Assert.Equal(800_000m, kpi.Cash);
        Assert.Equal(900_000m, kpi.CurrentAssets);
        Assert.Equal(100_000m, kpi.CurrentLiabilities);
        Assert.Equal(9m, kpi.CurrentRatio);
        Assert.Equal(100_000m, kpi.Revenue);
        Assert.Equal(-200_000m, kpi.NetProfit);
        Assert.Equal(-200m, kpi.NetMarginPercent);
        Assert.Equal(365m, kpi.DebtorDays);
        Assert.Null(kpi.CashRunwayMonths);
    }
}
