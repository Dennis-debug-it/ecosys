using System.Net;
using Ecosys.Finance.Api.Auth;
using Ecosys.Finance.Api.Controllers;
using Ecosys.Finance.Domain.Dimensions;
using Ecosys.Finance.Infrastructure.Reporting;
using Ecosys.Finance.Infrastructure.Services;
using Ecosys.Finance.Infrastructure.Services.Planning;

namespace Ecosys.Finance.IntegrationTests;

public sealed class AllocationTests(FinanceApiFactory factory) : IClassFixture<FinanceApiFactory>
{
    private static readonly DateOnly Jan15 = new(2026, 1, 15);
    private static readonly AllocationPeriodRequest January = new(new DateOnly(2026, 1, 1), new DateOnly(2026, 1, 31));

    private static Task<DimensionResponse> Dimension(TemplateBooks b, DimensionType type, string code) =>
        b.Maker.Post<DimensionResponse>(b.Url("/dimensions"), new DimensionRequest(type, code, code), HttpStatusCode.Created);

    private static JournalLineRequest Dr(Guid account, decimal amount, Guid? costCentre = null, Guid? project = null) =>
        new(account, amount, 0m, CostCentreId: costCentre, ProjectId: project);

    private static JournalLineRequest Cr(Guid account, decimal amount, Guid? costCentre = null, Guid? project = null) =>
        new(account, 0m, amount, CostCentreId: costCentre, ProjectId: project);

    [Fact]
    public async Task Fixed_percent_rule_moves_the_pool_once_and_undo_brings_it_back()
    {
        var b = await TemplateBooks.Create(factory);
        var ops = await Dimension(b, DimensionType.CostCentre, "OPS");
        var sales = await Dimension(b, DimensionType.CostCentre, "SALES");
        await b.Post("rent", Jan15, Dr(b.Account("6200"), 10_000m), Cr(b.Account("1110"), 10_000m));

        Assert.Equal("validation", await b.Maker.Fails(HttpMethod.Post, b.Url("/allocation-rules"), new AllocationRuleRequest("Rent", [b.Account("6200")],
            DimensionType.CostCentre, AllocationBasis.FixedPercent, [new(ops.Id, 60m), new(sales.Id, 30m)]), HttpStatusCode.BadRequest));
        Assert.Equal("validation", await b.Maker.Fails(HttpMethod.Post, b.Url("/allocation-rules"), new AllocationRuleRequest("Rent", [b.Account("4100")],
            DimensionType.CostCentre, AllocationBasis.FixedPercent, [new(ops.Id, 60m), new(sales.Id, 40m)]), HttpStatusCode.BadRequest));

        var rule = await b.Maker.Post<AllocationRuleResponse>(b.Url("/allocation-rules"), new AllocationRuleRequest("Rent", [b.Account("6200")],
            DimensionType.CostCentre, AllocationBasis.FixedPercent, [new(ops.Id, 60m), new(sales.Id, 40m)]), HttpStatusCode.Created);

        var preview = await b.Maker.Get<AllocationPreview>(b.Url($"/allocation-rules/{rule.Id}/preview?from=2026-01-01&to=2026-01-31"));
        Assert.Equal(10_000m, preview.Pool);
        Assert.Equal([6_000m, 4_000m], preview.Targets.Select(t => t.Amount));

        // Running is kept to people who may run allocations.
        var viewer = factory.ClientFor(b.TenantId, "viewer@example.test", Permissions.LedgerView);
        await viewer.Fails(HttpMethod.Post, b.Url($"/allocation-rules/{rule.Id}/run"), January, HttpStatusCode.Forbidden);

        var run = await b.Maker.Post<AllocationRunResponse>(b.Url($"/allocation-rules/{rule.Id}/run"), January, HttpStatusCode.Created);
        Assert.Equal(10_000m, run.Amount);
        Assert.Equal(10_000m, await b.Net("6200"));
        var byCentre = await b.Maker.Get<Profitability>(b.Url("/reports/profitability?by=CostCentre&from=2026-01-01&to=2026-01-31"));
        Assert.Equal(6_000m, byCentre.Rows.Single(r => r.Id == ops.Id).Costs.Total);
        Assert.Equal(4_000m, byCentre.Rows.Single(r => r.Id == sales.Id).Costs.Total);
        Assert.DoesNotContain(byCentre.Rows, r => r.Id == null);

        // Nothing is left in the pool, so a second run posts nothing.
        Assert.Equal(0m, (await b.Maker.Get<AllocationPreview>(b.Url($"/allocation-rules/{rule.Id}/preview?from=2026-01-01&to=2026-01-31"))).Pool);
        Assert.Equal("nothing_to_allocate", await b.Maker.Fails(HttpMethod.Post, b.Url($"/allocation-rules/{rule.Id}/run"), January, HttpStatusCode.UnprocessableEntity));
        var source = await b.Maker.Get<Ecosys.Finance.Infrastructure.Services.Ledger.JournalSource>(b.Url($"/journals/{run.JournalId}/source"));
        Assert.Equal($"/allocations/{rule.Id}", source.Link);

        var undone = await b.Maker.Post<AllocationRunResponse>(b.Url($"/allocation-runs/{run.Id}/undo"), new UndoAllocationRequest());
        Assert.NotNull(undone.ReversalJournalId);
        Assert.Equal(10_000m, (await b.Maker.Get<AllocationPreview>(b.Url($"/allocation-rules/{rule.Id}/preview?from=2026-01-01&to=2026-01-31"))).Pool);
        Assert.Equal("rule_has_runs", await b.Maker.Fails(HttpMethod.Delete, b.Url($"/allocation-rules/{rule.Id}"), null, HttpStatusCode.Conflict));
    }

    [Fact]
    public async Task Revenue_basis_shares_by_project_revenue_and_run_all_follows_the_sequence()
    {
        var b = await TemplateBooks.Create(factory);
        var admin = await Dimension(b, DimensionType.CostCentre, "ADMIN");
        var ops = await Dimension(b, DimensionType.CostCentre, "OPS");
        var p1 = await Dimension(b, DimensionType.Project, "P1");
        var p2 = await Dimension(b, DimensionType.Project, "P2");
        await b.Post("sales", Jan15, Dr(b.Account("1110"), 40_000m), Cr(b.Account("4200"), 30_000m, project: p1.Id), Cr(b.Account("4200"), 10_000m, project: p2.Id));
        await b.Post("admin", Jan15, Dr(b.Account("6300"), 1_000m, admin.Id), Cr(b.Account("1110"), 1_000m));

        // Step 1 moves the admin centre's utilities to operations; step 2 spreads operations' utilities over the projects by revenue.
        await b.Maker.Post<AllocationRuleResponse>(b.Url("/allocation-rules"), new AllocationRuleRequest("Admin to ops", [b.Account("6300")],
            DimensionType.CostCentre, AllocationBasis.FixedPercent, [new(ops.Id, 100m)], SourceCostCentreId: admin.Id, Sequence: 1), HttpStatusCode.Created);
        Assert.Equal("validation", await b.Maker.Fails(HttpMethod.Post, b.Url("/allocation-rules"), new AllocationRuleRequest("Bad", [b.Account("6300")],
            DimensionType.Project, AllocationBasis.Revenue, [new(p1.Id, 50m), new(p2.Id, 50m)]), HttpStatusCode.BadRequest));
        await b.Maker.Post<AllocationRuleResponse>(b.Url("/allocation-rules"), new AllocationRuleRequest("Ops to projects", [b.Account("6300")],
            DimensionType.Project, AllocationBasis.Revenue, [new(p1.Id), new(p2.Id)], SourceCostCentreId: ops.Id, Sequence: 2), HttpStatusCode.Created);

        var runs = await b.Maker.Post<List<AllocationRunResponse>>(b.Url("/allocation-rules/run"), January);
        Assert.Equal([1_000m, 1_000m], runs.Select(r => r.Amount));

        var byProject = await b.Maker.Get<Profitability>(b.Url("/reports/profitability?by=Project&from=2026-01-01&to=2026-01-31"));
        Assert.Equal(750m, byProject.Rows.Single(r => r.Id == p1.Id).Costs.Total);
        Assert.Equal(250m, byProject.Rows.Single(r => r.Id == p2.Id).Costs.Total);
        Assert.Equal(1_000m, await b.Net("6300"));
        Assert.Empty(await b.Maker.Post<List<AllocationRunResponse>>(b.Url("/allocation-rules/run"), January));
    }
}
