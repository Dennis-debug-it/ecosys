using System.Net;
using Ecosys.Finance.Api.Contracts;
using Ecosys.Finance.Api.Controllers;
using Ecosys.Finance.Infrastructure.Reporting;
using Ecosys.Finance.Infrastructure.Services;
using Ecosys.Finance.Infrastructure.Services.Tax;
using static Ecosys.Finance.IntegrationTests.TradeBooks;

namespace Ecosys.Finance.IntegrationTests;

public sealed class VatSettlementTests(FinanceApiFactory factory) : IClassFixture<FinanceApiFactory>
{
    private const string January = "from=2026-01-01&to=2026-01-31";
    private static readonly DateOnly Jan31 = new(2026, 1, 31);

    [Fact]
    public async Task Settling_a_period_clears_the_vat_accounts_to_the_payable_account_once()
    {
        var b = await TemplateBooks.Create(factory);
        var customer = await b.Customer("C001", withholdsVat: true);
        var invoice = await b.Invoice(customer, Jan10, Line(b.Account("4200"), 1, 100_000m, b.Tax("VAT16")));
        var supplier = await b.Supplier("S001");
        await b.Bill(supplier, new DateOnly(2026, 1, 12), "SUP-1", Line(b.Account("6400"), 1, 20_000m, b.Tax("VAT16")));
        var receipt = await b.Receipt(customer, new DateOnly(2026, 1, 25), b.Account("1110"), null, (invoice.Id, 116_000m));
        Assert.Equal(2_000m, receipt.WithholdingAmount);

        var payable = b.Account("2205");
        // Before the end of the period, or onto a VAT account, is refused.
        Assert.Equal("validation", await b.Maker.Fails(HttpMethod.Post, b.Url("/tax/vat-settlements"),
            new VatSettlementRequest(new DateOnly(2026, 1, 1), Jan31, payable, new DateOnly(2026, 1, 30)), HttpStatusCode.BadRequest));
        Assert.Equal("validation", await b.Maker.Fails(HttpMethod.Post, b.Url("/tax/vat-settlements"),
            new VatSettlementRequest(new DateOnly(2026, 1, 1), Jan31, b.Account("2200")), HttpStatusCode.BadRequest));

        var settled = await b.Maker.Post<VatSettlementResponse>(b.Url("/tax/vat-settlements"),
            new VatSettlementRequest(new DateOnly(2026, 1, 1), Jan31, payable), HttpStatusCode.Created);
        Assert.Equal((16_000m, 3_200m, 2_000m, 10_800m, Jan31), (settled.OutputVat, settled.InputVat, settled.WithholdingVatCredits, settled.NetVatPayable, settled.Date));

        var tb = await b.Maker.Get<TrialBalance>(b.Url("/reports/trial-balance?asOf=2026-01-31"));
        decimal Balance(string code) => tb.Rows.Where(r => r.Code == code).Sum(r => r.Credit - r.Debit);
        Assert.Equal((0m, 0m, 0m, 10_800m), (Balance("2200"), Balance("1230"), Balance("1210"), Balance("2205")));

        // The return's ledger check leaves the settlement out, so it still agrees with the return.
        var vat = await b.Maker.Get<VatReturn>(b.Url($"/tax/vat-return?{January}"));
        Assert.Equal((vat.OutputVat, vat.InputVat), (vat.LedgerOutputVat, vat.LedgerInputVat));

        // Paying KRA is an ordinary payment from the payable account, in February.
        await b.Post("kra-vat-jan", new DateOnly(2026, 2, 20), new JournalLineRequest(payable, 10_800m, 0m), new JournalLineRequest(b.Account("1110"), 0m, 10_800m));
        var february = await b.Maker.Get<VatReturn>(b.Url("/tax/vat-return?from=2026-02-01&to=2026-02-28"));
        Assert.Equal((0m, 0m), (february.LedgerOutputVat, february.LedgerInputVat));

        // One live settlement per period, overlapping ones included.
        Assert.Equal("already_settled", await b.Maker.Fails(HttpMethod.Post, b.Url("/tax/vat-settlements"),
            new VatSettlementRequest(new DateOnly(2026, 1, 1), Jan31, payable), HttpStatusCode.Conflict));
        Assert.Equal("already_settled", await b.Maker.Fails(HttpMethod.Post, b.Url("/tax/vat-settlements"),
            new VatSettlementRequest(new DateOnly(2026, 1, 15), new DateOnly(2026, 2, 15), payable), HttpStatusCode.Conflict));

        // The journal is reversed through the settlement, not on its own.
        Assert.Equal("subledger_journal", await b.Checker.Fails(HttpMethod.Post, b.Url($"/journals/{settled.JournalId}/reverse"),
            new ReverseJournalRequest(Jan31, "Wrong"), (HttpStatusCode)422));

        var reversed = await b.Maker.Post<VatSettlementResponse>(b.Url($"/tax/vat-settlements/{settled.Id}/reverse"), new ReverseVatSettlementRequest("Late bill"));
        Assert.True(reversed.IsReversed);
        Assert.NotNull(reversed.ReversalJournalId);
        tb = await b.Maker.Get<TrialBalance>(b.Url("/reports/trial-balance?asOf=2026-01-31"));
        Assert.Equal((16_000m, 0m), (Balance("2200"), Balance("2205")));
        Assert.Equal("already_reversed", await b.Maker.Fails(HttpMethod.Post, b.Url($"/tax/vat-settlements/{settled.Id}/reverse"),
            new ReverseVatSettlementRequest("Again"), HttpStatusCode.Conflict));

        // A late January bill, then the period settled again with it.
        await b.Bill(supplier, new DateOnly(2026, 1, 28), "SUP-2", Line(b.Account("6400"), 1, 5_000m, b.Tax("VAT16")));
        var again = await b.Maker.Post<VatSettlementResponse>(b.Url("/tax/vat-settlements"),
            new VatSettlementRequest(new DateOnly(2026, 1, 1), Jan31, payable), HttpStatusCode.Created);
        Assert.Equal((4_000m, 10_000m), (again.InputVat, again.NetVatPayable));

        var list = await b.Maker.Get<List<VatSettlementResponse>>(b.Url($"/tax/vat-settlements?{January}"));
        Assert.Equal(2, list.Count);
        Assert.Single(list, s => !s.IsReversed);
    }

    [Fact]
    public async Task A_period_with_no_vat_has_nothing_to_settle()
    {
        var b = await TemplateBooks.Create(factory);
        Assert.Equal("nothing_to_settle", await b.Maker.Fails(HttpMethod.Post, b.Url("/tax/vat-settlements"),
            new VatSettlementRequest(new DateOnly(2026, 1, 1), Jan31, b.Account("2205")), (HttpStatusCode)422));
    }
}
