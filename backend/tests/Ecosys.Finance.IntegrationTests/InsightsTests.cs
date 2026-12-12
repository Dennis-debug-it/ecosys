using System.Net;
using Ecosys.Finance.Api.Auth;
using Ecosys.Finance.Api.Contracts;
using Ecosys.Finance.Api.Controllers;
using Ecosys.Finance.Domain.Budgets;
using Ecosys.Finance.Infrastructure.Reporting;
using Ecosys.Finance.Infrastructure.Services;
using Ecosys.Finance.Infrastructure.Services.Insights;
using Ecosys.Finance.Infrastructure.Services.Planning;
using Ecosys.Finance.Infrastructure.Services.Trade;

namespace Ecosys.Finance.IntegrationTests;

public sealed class InsightsTests(FinanceApiFactory factory) : IClassFixture<FinanceApiFactory>
{
    private static TradeLineRequest Line(Guid account, string description, decimal amount, Guid? tax = null) => new(account, description, 1, amount, null, tax);

    [Fact]
    public async Task Suggestions_follow_the_supplier_and_similar_descriptions()
    {
        var b = await TemplateBooks.Create(factory);
        var power = await b.Supplier("KPLC");
        var landlord = await b.Supplier("LAND");
        await b.Bill(power, new DateOnly(2026, 1, 10), "KP-1", Line(b.Account("6300"), "Electricity tokens January", 4_000m, b.Tax("VAT16")));
        await b.Bill(power, new DateOnly(2026, 2, 10), "KP-2", Line(b.Account("6300"), "Electricity tokens February", 4_200m, b.Tax("VAT16")));
        await b.Bill(landlord, new DateOnly(2026, 2, 1), "R-2", Line(b.Account("6200"), "Office rent February", 50_000m));

        var bySupplier = await b.Maker.Get<List<AccountSuggestion>>(b.Url($"/suggestions/accounts?context=Purchases&partyId={power.Id}"));
        Assert.Equal(b.Account("6300"), bySupplier[0].AccountId);
        Assert.Equal(b.Tax("VAT16"), bySupplier[0].TaxCodeId);
        Assert.Equal(2, bySupplier[0].Uses);
        Assert.StartsWith("Used on 2 of this party's", bySupplier[0].Reason);

        // A new supplier: the words alone point to the account; numbers and filler words are ignored.
        var byWords = await b.Maker.Get<List<AccountSuggestion>>(b.Url("/suggestions/accounts?context=Purchases&description=Rent%20for%20March%202026"));
        Assert.Equal(b.Account("6200"), byWords.Single().AccountId);
        Assert.Empty(await b.Maker.Get<List<AccountSuggestion>>(b.Url("/suggestions/accounts?context=Sales&description=Electricity")));
        Assert.Empty(await b.Maker.Get<List<AccountSuggestion>>(b.Url("/suggestions/accounts?context=Cashbook&description=2026")));
        Assert.Equal(["electricity", "tokens"], CategorisationService.Words("INV-0042 Electricity tokens, 12/03/2026 KES").Order());
    }

    [Fact]
    public async Task Variance_is_explained_by_budget_last_year_and_drivers_and_comments_stay_with_the_period()
    {
        var b = await TemplateBooks.Create(factory);
        await b.Maker.Post<FiscalYearResponse>(b.Url("/fiscal-years"), new CreateFiscalYearRequest("FY2025", new DateOnly(2025, 1, 1), new DateOnly(2025, 12, 31)),
            HttpStatusCode.Created);
        var power = await b.Supplier("KPLC");
        var water = await b.Supplier("NCWSC");
        await b.Bill(power, new DateOnly(2025, 3, 10), "KP-0", Line(b.Account("6300"), "Electricity March 2025", 5_000m));
        await b.Bill(power, new DateOnly(2026, 3, 10), "KP-1", Line(b.Account("6300"), "Electricity March 2026", 8_000m));
        await b.Bill(water, new DateOnly(2026, 3, 12), "W-1", Line(b.Account("6300"), "Water March", 1_500m));
        await b.Post("generator", new DateOnly(2026, 3, 20), new JournalLineRequest(b.Account("6300"), 500m, 0m, Description: "Generator fuel 20 Mar"),
            new JournalLineRequest(b.Account("1110"), 0m, 500m));

        var budget = await b.Maker.Post<BudgetResponse>(b.Url("/budgets"), new BudgetRequest(b.Year.Id, BudgetKind.Budget, "Operating budget", null,
            [new BudgetLineRequest(b.Account("6300"), Amounts: Enumerable.Repeat(6_000m, 12).ToList())]), HttpStatusCode.Created);
        await b.Maker.Post<BudgetResponse>(b.Url($"/budgets/{budget.Id}/submit"), null);
        await b.Checker.Post<BudgetResponse>(b.Url($"/budgets/{budget.Id}/approve"), null);

        var x = await b.Maker.Get<VarianceExplanation>(b.Url($"/reports/variance-explanation?accountId={b.Account("6300")}&from=2026-03-01&to=2026-03-31"));
        Assert.Equal((10_000m, 6_000m, 5_000m), (x.Actual, x.Budget!.Value, x.PriorYear));
        Assert.Equal((4_000m, 66.7m, false), (x.VsBudget!.Value, x.VsBudgetPercent!.Value, x.Favourable!.Value));
        Assert.Equal((5_000m, 100m), (x.VsPriorYear, x.VsPriorYearPercent!.Value));
        Assert.Equal(("Supplier KPLC", DriverKind.Increased, 3_000m), (x.Drivers[0].Label, x.Drivers[0].Kind, x.Drivers[0].Change));
        Assert.Contains(x.Drivers, d => d is { Label: "Supplier NCWSC", Kind: DriverKind.New, Actual: 1_500m });
        Assert.Contains(x.Drivers, d => d is { Label: "Generator Fuel", Kind: DriverKind.New });
        Assert.Equal(8_000m, x.LargestItems[0].Amount);
        Assert.StartsWith("6300 Utilities is KES 4,000 (67%) above budget", x.Narrative[0]);
        Assert.Contains("adverse", x.Narrative[0]);
        Assert.Equal("validation", await b.Maker.Fails(HttpMethod.Get,
            b.Url($"/reports/variance-explanation?accountId={b.Account("1110")}&from=2026-03-01&to=2026-03-31"), null, HttpStatusCode.BadRequest));

        var comment = await b.Maker.Post<VarianceCommentResponse>(b.Url("/variance-comments"), new VarianceCommentRequest(b.Account("6300"),
            new DateOnly(2026, 3, 1), new DateOnly(2026, 3, 31), "Tariff rise from March; generator ran during outages.", FollowUpBy: new DateOnly(2026, 4, 30)),
            HttpStatusCode.Created);
        Assert.Equal("maker@example.test", comment.Author);
        Assert.Single(await b.Checker.Get<List<VarianceCommentResponse>>(b.Url("/variance-comments?from=2026-01-01&to=2026-03-31")));
        Assert.Empty(await b.Checker.Get<List<VarianceCommentResponse>>(b.Url("/variance-comments?from=2026-04-01&to=2026-04-30")));
        Assert.Equal("not_author", await b.Checker.Fails(HttpMethod.Put, b.Url($"/variance-comments/{comment.Id}"), new VarianceCommentEdit("Mine now"),
            HttpStatusCode.UnprocessableEntity));
        var edited = await b.Maker.Send<VarianceCommentResponse>(HttpMethod.Put, b.Url($"/variance-comments/{comment.Id}"), new VarianceCommentEdit("Tariff rise from March."), HttpStatusCode.OK);
        Assert.Equal("Tariff rise from March.", edited.Text);
        Assert.Equal(HttpStatusCode.NoContent, (await b.Maker.DeleteAsync(b.Url($"/variance-comments/{comment.Id}"))).StatusCode);
        Assert.Empty(await b.Maker.Get<List<VarianceCommentResponse>>(b.Url("/variance-comments?from=2026-03-01&to=2026-03-31")));
    }

    [Fact]
    public async Task Assistant_is_off_without_a_key()
    {
        var b = await TemplateBooks.Create(factory);
        Assert.False((await b.Maker.Get<AssistantStatus>(b.Url("/assistant/status"))).Enabled);
        Assert.Equal("assistant_disabled", await b.Maker.Fails(HttpMethod.Post, b.Url("/assistant/ask"), new AssistantRequest("What was revenue in March?"),
            HttpStatusCode.UnprocessableEntity));
    }
}
