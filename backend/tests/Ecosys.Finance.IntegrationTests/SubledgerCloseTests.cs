using System.Net;
using Ecosys.Finance.Api.Auth;
using Ecosys.Finance.Api.Contracts;
using Ecosys.Finance.Api.Controllers;
using Ecosys.Finance.Domain.Assets;
using Ecosys.Finance.Domain.Periods;
using Ecosys.Finance.Infrastructure.Services;
using Ecosys.Finance.Infrastructure.Services.Assets;
using Ecosys.Finance.Infrastructure.Services.Trade;
using static Ecosys.Finance.IntegrationTests.Books;
using static Ecosys.Finance.IntegrationTests.TradeBooks;

namespace Ecosys.Finance.IntegrationTests;

/// <summary>Month end closes the sub-ledgers first, each after its checks, then the general ledger.</summary>
public sealed class SubledgerCloseTests(FinanceApiFactory factory) : IClassFixture<FinanceApiFactory>
{
    private static readonly DateOnly Jan20 = new(2026, 1, 20);

    private static Guid January(TemplateBooks b) => b.Year.Periods.Single(p => p.Number == 1).Id;

    [Fact]
    public async Task Closed_receivables_stop_invoicing_while_the_ledger_stays_open_for_adjustments()
    {
        var b = await TemplateBooks.Create(factory);
        var customer = await b.Customer("C001");
        await b.Invoice(customer, Jan10, Line(b.Account("4200"), 1, 1_000m));

        var period = await b.Checker.Post<PeriodResponse>(b.Url($"/periods/{January(b)}/subledgers/Receivables/close"), new PeriodStatusRequest("AR done"));
        Assert.Equal(PeriodStatus.Open, period.Status);
        Assert.Equal([Subledger.Receivables], period.ClosedSubledgers);

        // An invoice dated in January is refused; the draft stays and can be dated in February.
        var draft = await b.Maker.Post<TradeDocumentResponse>(b.Url("/sales-invoices"),
            new TradeDocumentRequest(customer.Id, Jan20, [Line(b.Account("4200"), 1, 500m)]), HttpStatusCode.Created);
        Assert.Equal("subledger_closed", await b.Maker.Fails(HttpMethod.Post, b.Url($"/sales-invoices/{draft.Id}/post"), null, HttpStatusCode.UnprocessableEntity));
        // A receipt is receivables too.
        Assert.Equal("subledger_closed", await b.Maker.Fails(HttpMethod.Post, b.Url("/receipts"),
            new SettlementRequest(customer.Id, Jan20, b.Account("1110"), Domain.Trade.PaymentMethod.BankTransfer, 100m), HttpStatusCode.UnprocessableEntity));

        // General ledger adjustments and other sub-ledgers still post in January.
        await b.Post("accrual", Jan20, Dr(b.Account("6200"), 300m), Cr(b.Account("2300"), 300m));
        var supplier = await b.Supplier("S001");
        await b.Bill(supplier, Jan20, "B-1", Line(b.Account("6200"), 1, 200m));

        // Reopening needs the reopen permission and a reason.
        Assert.Equal("validation", await b.Checker.Fails(HttpMethod.Post, b.Url($"/periods/{January(b)}/subledgers/Receivables/reopen"),
            new PeriodStatusRequest(""), HttpStatusCode.BadRequest));
        var closer = factory.ClientFor(b.TenantId, "accountant@example.test", Permissions.PeriodsClose);
        await closer.Fails(HttpMethod.Post, b.Url($"/periods/{January(b)}/subledgers/Receivables/reopen"), new PeriodStatusRequest("Late sale"), HttpStatusCode.Forbidden);
        period = await b.Checker.Post<PeriodResponse>(b.Url($"/periods/{January(b)}/subledgers/Receivables/reopen"), new PeriodStatusRequest("Late sale"));
        Assert.Empty(period.ClosedSubledgers);
        await b.Maker.Post<TradeDocumentResponse>(b.Url($"/sales-invoices/{draft.Id}/post"), null);
    }

    [Fact]
    public async Task Period_close_runs_every_check_and_records_the_sub_ledgers_first()
    {
        var b = await TemplateBooks.Create(factory);
        var customer = await b.Customer("C001");
        await b.Invoice(customer, Jan10, Line(b.Account("4200"), 1, 1_000m));
        // Posted straight to the receivables control account, outside the sub-ledger.
        var stray = await b.Post("stray", Jan20, Dr(customer.ControlAccountId, 250m), Cr(b.Account("4200"), 250m));
        await Capitalised(b, 12_000m, Jan10);

        var checks = await b.Checker.Get<PeriodCloseChecklist>(b.Url($"/periods/{January(b)}/close-checks"));
        Assert.False(checks.ReadyToClose);
        var receivables = checks.Subledgers.Single(s => s.Ledger == Subledger.Receivables);
        Assert.Contains(receivables.Problems, p => p.Contains("250.00"));
        var assets = checks.Subledgers.Single(s => s.Ledger == Subledger.FixedAssets);
        Assert.Contains(assets.Problems, p => p.Contains("depreciation of 1,000.00"));
        Assert.True(checks.Subledgers.Single(s => s.Ledger == Subledger.Payables).Ready);

        Assert.Equal("close_blocked", await b.Checker.Fails(HttpMethod.Post, b.Url($"/periods/{January(b)}/close"), new PeriodStatusRequest(null), HttpStatusCode.UnprocessableEntity));
        Assert.Equal("close_blocked", await b.Checker.Fails(HttpMethod.Post, b.Url($"/periods/{January(b)}/subledgers/FixedAssets/close"), null, HttpStatusCode.UnprocessableEntity));

        // Fix both: reverse the stray posting and run depreciation.
        await b.Checker.Post<JournalResponse>(b.Url($"/journals/{stray.Id}/reverse"), new ReverseJournalRequest(Jan20, "Belongs in the sub-ledger"), HttpStatusCode.Created);
        await b.Maker.Post<DepreciationRun>(b.Url("/fixed-assets/depreciation"), new DepreciationRunRequest(new DateOnly(2026, 1, 31)));

        await b.Checker.Post<PeriodResponse>(b.Url($"/periods/{January(b)}/subledgers/Payables/close"), new PeriodStatusRequest("AP done"));
        var closed = await b.Checker.Post<PeriodResponse>(b.Url($"/periods/{January(b)}/close"), new PeriodStatusRequest("Month end"));
        Assert.Equal(PeriodStatus.Closed, closed.Status);
        Assert.Equal(Subledgers.Each, closed.ClosedSubledgers);

        var history = await b.Checker.Get<List<PeriodStatusChangeResponse>>(b.Url($"/periods/{January(b)}/history"));
        Assert.Equal([Subledger.Payables, Subledger.Cash, Subledger.FixedAssets, Subledger.Receivables, null], history.Select(h => h.Subledger));
        Assert.All(history, h => Assert.Equal(PeriodStatus.Closed, h.ToStatus));
        Assert.Equal("Month end", history[^1].Reason);

        // Reopening the period for an adjustment leaves the sub-ledgers closed; a sub-ledger reopens only in an open period.
        await b.Checker.Fails(HttpMethod.Post, b.Url($"/periods/{January(b)}/subledgers/Receivables/reopen"), new PeriodStatusRequest("Late sale"), HttpStatusCode.UnprocessableEntity);
        var reopened = await b.Checker.Post<PeriodResponse>(b.Url($"/periods/{January(b)}/reopen"), new PeriodStatusRequest("Audit adjustment"));
        Assert.Equal(Subledgers.Each, reopened.ClosedSubledgers);
        await b.Post("audit-adj", Jan20, Dr(b.Account("6200"), 50m), Cr(b.Account("2300"), 50m));
        Assert.Equal("subledger_closed", await b.Maker.Fails(HttpMethod.Post, b.Url("/receipts"),
            new SettlementRequest(customer.Id, Jan20, b.Account("1110"), Domain.Trade.PaymentMethod.BankTransfer, 100m), HttpStatusCode.UnprocessableEntity));
    }

    private static async Task<FixedAssetResponse> Capitalised(TemplateBooks b, decimal cost, DateOnly date)
    {
        var category = await b.Maker.Post<AssetCategoryResponse>(b.Url("/asset-categories"), new AssetCategoryRequest("IT", new AssetCategorySettings(
            "Computers", b.Account("1520"), b.Account("1590"), b.Account("6600"), b.Account("4910"), b.Account("6610"), b.Account("3300"),
            DepreciationMethod.StraightLine, 12, 0m, 0m, 25m, DepreciationMethod.StraightLine)), HttpStatusCode.Created);
        var asset = await b.Maker.Post<FixedAssetResponse>(b.Url("/fixed-assets"),
            new FixedAssetRequest(category.Id, "Dell laptop", date, date, cost, SerialNumber: "SN-1"), HttpStatusCode.Created);
        return await b.Maker.Post<FixedAssetResponse>(b.Url($"/fixed-assets/{asset.Id}/capitalise"), new CapitaliseRequest(b.Account("1110")));
    }
}
