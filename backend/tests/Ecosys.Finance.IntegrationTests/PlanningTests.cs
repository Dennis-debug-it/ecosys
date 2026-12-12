using System.Net;
using Ecosys.Finance.Api.Auth;
using Ecosys.Finance.Api.Contracts;
using Ecosys.Finance.Api.Controllers;
using Ecosys.Finance.Domain.Budgets;
using Ecosys.Finance.Domain.Dimensions;
using Ecosys.Finance.Infrastructure.Reporting;
using Ecosys.Finance.Infrastructure.Services;
using Ecosys.Finance.Infrastructure.Services.Planning;
using Ecosys.Finance.Infrastructure.Services.Trade;

namespace Ecosys.Finance.IntegrationTests;

public sealed class PlanningTests(FinanceApiFactory factory) : IClassFixture<FinanceApiFactory>
{
    private static readonly DateOnly Jan15 = new(2026, 1, 15);
    private static readonly DateOnly Feb15 = new(2026, 2, 15);

    private static Task<DimensionResponse> Dimension(TemplateBooks b, DimensionType type, string code, Guid? parent = null) =>
        b.Maker.Post<DimensionResponse>(b.Url("/dimensions"), new DimensionRequest(type, code, $"{type} {code}", parent), HttpStatusCode.Created);

    private static JournalLineRequest Dr(Guid account, decimal amount, Guid? costCentre = null, Guid? project = null) =>
        new(account, amount, 0m, CostCentreId: costCentre, ProjectId: project);

    private static JournalLineRequest Cr(Guid account, decimal amount, Guid? costCentre = null, Guid? project = null) =>
        new(account, 0m, amount, CostCentreId: costCentre, ProjectId: project);

    [Fact]
    public async Task Required_dimension_is_enforced_and_profit_and_loss_filters_by_cost_centre_with_children()
    {
        var b = await TemplateBooks.Create(factory);
        var division = await Dimension(b, DimensionType.CostCentre, "OPS");
        var nairobi = await Dimension(b, DimensionType.CostCentre, "NBO", division.Id);
        var mombasa = await Dimension(b, DimensionType.CostCentre, "MSA");
        var project = await Dimension(b, DimensionType.Project, "P001");

        // A cost centre cannot sit under itself through a child.
        Assert.Equal("validation", await b.Maker.Fails(HttpMethod.Put, b.Url($"/dimensions/{division.Id}"),
            new DimensionUpdateRequest("Ops", nairobi.Id, null, true), HttpStatusCode.BadRequest));

        await b.Maker.Put(b.Url("/dimensions/rules"), new DimensionRulesRequest(b.Account("6200"), [DimensionType.CostCentre]));
        Assert.Equal("dimension_required", await b.Maker.Fails(HttpMethod.Post, b.Url("/postings"),
            new SystemPostingRequest("rent-0", "Test", "R0", Jan15, "Rent", null, [Dr(b.Account("6200"), 1000m), Cr(b.Account("1110"), 1000m)]),
            HttpStatusCode.UnprocessableEntity));
        // A project tag is not a cost centre.
        Assert.Equal("not_found", await b.Maker.Fails(HttpMethod.Post, b.Url("/postings"),
            new SystemPostingRequest("rent-x", "Test", "RX", Jan15, "Rent", null, [Dr(b.Account("6200"), 1000m, costCentre: project.Id), Cr(b.Account("1110"), 1000m)]),
            HttpStatusCode.NotFound));

        await b.Post("rent-nbo", Jan15, Dr(b.Account("6200"), 1000m, nairobi.Id), Cr(b.Account("1110"), 1000m));
        await b.Post("rent-msa", Jan15, Dr(b.Account("6200"), 400m, mombasa.Id), Cr(b.Account("1110"), 400m));
        await b.Post("sales-nbo", Jan15, Dr(b.Account("1110"), 5000m), Cr(b.Account("4100"), 5000m, nairobi.Id));

        var ops = await b.Maker.Get<ProfitAndLoss>(b.Url($"/reports/profit-and-loss?from=2026-01-01&to=2026-01-31&costCentreId={division.Id}"));
        Assert.Equal(4000m, ops.ProfitForPeriod);
        var msa = await b.Maker.Get<ProfitAndLoss>(b.Url($"/reports/profit-and-loss?from=2026-01-01&to=2026-01-31&costCentreId={mombasa.Id}"));
        Assert.Equal(-400m, msa.ProfitForPeriod);
        var all = await b.Maker.Get<ProfitAndLoss>(b.Url("/reports/profit-and-loss?from=2026-01-01&to=2026-01-31"));
        Assert.Equal(3600m, all.ProfitForPeriod);

        // An inactive cost centre takes no new postings.
        await b.Maker.Put(b.Url($"/dimensions/{mombasa.Id}"), new DimensionUpdateRequest("Mombasa", null, null, false));
        Assert.Equal("dimension_inactive", await b.Maker.Fails(HttpMethod.Post, b.Url("/postings"),
            new SystemPostingRequest("rent-msa2", "Test", "R2", Feb15, "Rent", null, [Dr(b.Account("6200"), 1m, mombasa.Id), Cr(b.Account("1110"), 1m)]),
            HttpStatusCode.UnprocessableEntity));
    }

    [Fact]
    public async Task Budget_approval_is_segregated_and_a_revision_supersedes_the_approved_version()
    {
        var b = await TemplateBooks.Create(factory);
        var created = await b.Maker.Post<BudgetResponse>(b.Url("/budgets"), new BudgetRequest(b.Year.Id, BudgetKind.Budget, "Operating budget", null,
        [
            new BudgetLineRequest(b.Account("4100"), Annual: 120_000.05m),
            new BudgetLineRequest(b.Account("6200"), Amounts: Enumerable.Repeat(1000m, 12).ToList()),
        ]), HttpStatusCode.Created);
        Assert.Equal(120_000.05m, created.Income);
        Assert.Equal(12_000m, created.Expenses);
        var sales = created.Lines!.Single(l => l.AccountId == b.Account("4100"));
        Assert.Equal(10_000m, sales.Amounts[0]);
        Assert.Equal(10_000.05m, sales.Amounts[11]);

        // Wrong number of periods.
        Assert.Equal("validation", await b.Maker.Fails(HttpMethod.Put, b.Url($"/budgets/{created.Id}"),
            new BudgetUpdateRequest("Operating budget", null, [new BudgetLineRequest(b.Account("6200"), Amounts: [1m, 2m])]), HttpStatusCode.BadRequest));

        await b.Maker.Post<BudgetResponse>(b.Url($"/budgets/{created.Id}/submit"), null);
        Assert.Equal("segregation_of_duties", await b.Maker.Fails(HttpMethod.Post, b.Url($"/budgets/{created.Id}/approve"), null, HttpStatusCode.UnprocessableEntity));
        var approved = await b.Checker.Post<BudgetResponse>(b.Url($"/budgets/{created.Id}/approve"), null);
        Assert.Equal(BudgetStatus.Approved, approved.Status);
        Assert.Equal("not_draft", await b.Maker.Fails(HttpMethod.Put, b.Url($"/budgets/{created.Id}"),
            new BudgetUpdateRequest("Operating budget", null, []), HttpStatusCode.UnprocessableEntity));

        var revision = await b.Maker.Post<BudgetResponse>(b.Url($"/budgets/{created.Id}/revise"), null);
        Assert.Equal((2, BudgetStatus.Draft, created.Id), (revision.Revision, revision.Status, revision.RevisionOf));
        Assert.Equal("revision_open", await b.Maker.Fails(HttpMethod.Post, b.Url($"/budgets/{created.Id}/revise"), null, HttpStatusCode.Conflict));
        await b.Maker.Post<BudgetResponse>(b.Url($"/budgets/{revision.Id}/submit"), null);
        await b.Checker.Post<BudgetResponse>(b.Url($"/budgets/{revision.Id}/approve"), null);
        var first = await b.Maker.Get<BudgetResponse>(b.Url($"/budgets/{created.Id}"));
        Assert.Equal(BudgetStatus.Superseded, first.Status);
    }

    [Fact]
    public async Task Budget_vs_actual_and_rolling_forecast_use_actuals_by_period()
    {
        var b = await TemplateBooks.Create(factory);
        var budget = await b.Maker.Post<BudgetResponse>(b.Url("/budgets"), new BudgetRequest(b.Year.Id, BudgetKind.Budget, "FY budget", null,
        [
            new BudgetLineRequest(b.Account("4100"), Annual: 120_000m),
            new BudgetLineRequest(b.Account("6200"), Annual: 24_000m),
        ]), HttpStatusCode.Created);
        await b.Maker.Post<BudgetResponse>(b.Url($"/budgets/{budget.Id}/submit"), null);
        await b.Checker.Post<BudgetResponse>(b.Url($"/budgets/{budget.Id}/approve"), null);

        await b.Post("s1", Jan15, Dr(b.Account("1110"), 12_000m), Cr(b.Account("4100"), 12_000m));
        await b.Post("r1", Jan15, Dr(b.Account("6200"), 2_500m), Cr(b.Account("1110"), 2_500m));
        await b.Post("s2", Feb15, Dr(b.Account("1110"), 9_000m), Cr(b.Account("4100"), 9_000m));

        var report = await b.Maker.Get<BudgetVsActual>(b.Url($"/reports/budget-vs-actual?budgetId={budget.Id}&throughPeriod=2"));
        var sales = report.Income.Single(r => r.Code == "4100");
        Assert.Equal((20_000m, 21_000m, 1_000m, true), (sales.BudgetTotal, sales.ActualTotal, sales.Variance, sales.Favourable));
        var rent = report.Expenses.Single(r => r.Code == "6200");
        Assert.Equal((4_000m, 2_500m, -1_500m, true), (rent.BudgetTotal, rent.ActualTotal, rent.Variance, rent.Favourable));
        Assert.Equal(18_500m, report.NetProfit.Actual);
        Assert.Equal(16_000m, report.NetProfit.Budget);

        // A forecast seeded from the budget's year, rolled forward with January's actuals.
        var forecast = await b.Maker.Post<BudgetResponse>(b.Url("/budgets"), new BudgetRequest(b.Year.Id, BudgetKind.Forecast, "Q1 forecast", null,
            [new BudgetLineRequest(b.Account("4100"), Annual: 120_000m), new BudgetLineRequest(b.Account("6200"), Annual: 24_000m)]), HttpStatusCode.Created);
        await b.Maker.Post<BudgetResponse>(b.Url($"/budgets/{forecast.Id}/submit"), null);
        await b.Checker.Post<BudgetResponse>(b.Url($"/budgets/{forecast.Id}/approve"), null);
        var rolled = await b.Maker.Post<BudgetResponse>(b.Url($"/budgets/{forecast.Id}/roll-forward"), new RollForwardRequest(new DateOnly(2026, 1, 31)));
        Assert.Equal(new DateOnly(2026, 1, 31), rolled.ActualsThrough);
        Assert.Equal(12_000m, rolled.Lines!.Single(l => l.AccountId == b.Account("4100")).Amounts[0]);
        Assert.Equal(10_000m, rolled.Lines!.Single(l => l.AccountId == b.Account("4100")).Amounts[1]);

        var outlook = await b.Maker.Get<RollingForecast>(b.Url($"/reports/rolling-forecast?forecastId={forecast.Id}&asOf=2026-02-28"));
        Assert.Equal(2, outlook.ActualPeriods);
        Assert.Equal(budget.Id, outlook.BudgetId);
        var salesOutlook = outlook.Rows.Single(r => r.Code == "4100");
        Assert.Equal((21_000m, 100_000m, 121_000m, 1_000m), (salesOutlook.ActualToDate, salesOutlook.RemainingForecast, salesOutlook.Outlook, salesOutlook.Variance));
    }

    [Fact]
    public async Task Budget_lines_import_from_csv_and_seed_from_last_year()
    {
        var b = await TemplateBooks.Create(factory);
        var cc = await Dimension(b, DimensionType.CostCentre, "NBO");
        await b.Post("s1", Jan15, Dr(b.Account("1110"), 10_000m), Cr(b.Account("4100"), 10_000m));
        var next = await b.Maker.Post<FiscalYearResponse>(b.Url("/fiscal-years"),
            new CreateFiscalYearRequest("FY2027", new DateOnly(2027, 1, 1), new DateOnly(2027, 12, 31)), HttpStatusCode.Created);

        var seeded = await b.Maker.Post<BudgetResponse>(b.Url("/budgets"),
            new BudgetRequest(next.Id, BudgetKind.Budget, "FY2027", SeedFromFiscalYearId: b.Year.Id, GrowthPercent: 10m), HttpStatusCode.Created);
        var line = seeded.Lines!.Single();
        Assert.Equal((b.Account("4100"), 11_000m, 0m), (line.AccountId, line.Amounts[0], line.Amounts[1]));

        using var form = new MultipartFormDataContent();
        form.Add(new StringContent("account_code,cost_centre,annual\n4100,NBO,\"12,000.00\"\n6200,,6000\n"), "file", "budget.csv");
        var response = await b.Maker.PostAsync(b.Url($"/budgets/{seeded.Id}/import"), form);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var imported = await b.Maker.Get<BudgetResponse>(b.Url($"/budgets/{seeded.Id}"));
        Assert.Equal(2, imported.Lines!.Count);
        Assert.Equal(cc.Id, imported.Lines.Single(l => l.AccountId == b.Account("4100")).CostCentreId);
        Assert.Equal((12_000m, 6_000m), (imported.Income, imported.Expenses));

        using var bad = new MultipartFormDataContent();
        bad.Add(new StringContent("account_code,annual\n9999,100\n"), "file", "budget.csv");
        var failed = await b.Maker.PostAsync(b.Url($"/budgets/{seeded.Id}/import"), bad);
        Assert.Equal(HttpStatusCode.UnprocessableEntity, failed.StatusCode);
    }

    [Fact]
    public async Task Project_profitability_rolls_up_sub_projects()
    {
        var b = await TemplateBooks.Create(factory);
        var customer = await b.Maker.Post<PartyResponse>(b.Url("/customers"),
            new CreatePartyRequest("C001", "Acme Ltd", "KES"), HttpStatusCode.Created);
        var fitout = await Dimension(b, DimensionType.Project, "FIT");
        var phase = await Dimension(b, DimensionType.Project, "FIT-1", fitout.Id);
        await b.Maker.Put(b.Url($"/dimensions/{fitout.Id}/project"),
            new ProjectDetailsRequest(customer.Id, new DateOnly(2026, 1, 1), null, 50_000m, ProjectStatus.Active));

        await b.Post("p1", Jan15, Dr(b.Account("1110"), 20_000m), Cr(b.Account("4100"), 20_000m, project: fitout.Id));
        await b.Post("p2", Jan15, Dr(b.Account("6400"), 8_000m, project: phase.Id), Cr(b.Account("1110"), 8_000m));

        var report = await b.Maker.Get<ProjectProfitability>(b.Url("/reports/project-profitability?to=2026-12-31"));
        var top = report.Projects.Single(p => p.Code == "FIT");
        Assert.Equal((20_000m, 8_000m, 12_000m, 60m, 40m), (top.Revenue, top.Costs, top.Margin, top.MarginPercent, top.BilledPercent));
        Assert.Equal(8_000m, report.Projects.Single(p => p.Code == "FIT-1").Costs);
        Assert.Equal(12_000m, report.Margin);
    }

    [Fact]
    public async Task Dimension_and_budget_endpoints_need_their_permissions()
    {
        var b = await TemplateBooks.Create(factory);
        var viewer = factory.ClientFor(b.TenantId, "viewer@example.test", Permissions.LedgerView);
        await viewer.Fails(HttpMethod.Post, b.Url("/dimensions"), new DimensionRequest(DimensionType.Department, "FIN", "Finance"), HttpStatusCode.Forbidden);
        await viewer.Fails(HttpMethod.Post, b.Url("/budgets"), new BudgetRequest(b.Year.Id, BudgetKind.Budget, "x"), HttpStatusCode.Forbidden);
        var preparer = factory.ClientFor(b.TenantId, "preparer@example.test", Permissions.LedgerView, Permissions.BudgetsManage);
        var draft = await preparer.Post<BudgetResponse>(b.Url("/budgets"),
            new BudgetRequest(b.Year.Id, BudgetKind.Budget, "x", null, [new BudgetLineRequest(b.Account("6200"), Annual: 1200m)]), HttpStatusCode.Created);
        await preparer.Post<BudgetResponse>(b.Url($"/budgets/{draft.Id}/submit"), null);
        await preparer.Fails(HttpMethod.Post, b.Url($"/budgets/{draft.Id}/approve"), null, HttpStatusCode.Forbidden);
        Assert.Single(await viewer.Get<List<BudgetResponse>>(b.Url("/budgets")));
    }
}
