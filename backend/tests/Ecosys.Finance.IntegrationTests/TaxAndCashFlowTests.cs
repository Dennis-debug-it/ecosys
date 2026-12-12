using System.Net;
using Ecosys.Finance.Api.Contracts;
using Ecosys.Finance.Api.Controllers;
using Ecosys.Finance.Domain.Tax;
using Ecosys.Finance.Domain.Trade;
using Ecosys.Finance.Infrastructure.Reporting;
using Ecosys.Finance.Infrastructure.Services;
using Ecosys.Finance.Infrastructure.Services.Trade;
using static Ecosys.Finance.IntegrationTests.TradeBooks;

namespace Ecosys.Finance.IntegrationTests;

public sealed class TaxAndCashFlowTests(FinanceApiFactory factory) : IClassFixture<FinanceApiFactory>
{
    private const string January = "from=2026-01-01&to=2026-01-31";

    [Fact]
    public async Task Vat_return_nets_credit_notes_and_withholding_credits_and_agrees_with_the_ledger()
    {
        var b = await TemplateBooks.Create(factory);
        var customer = await b.Customer("C001", withholdsVat: true);
        var invoice = await b.Invoice(customer, Jan10, Line(b.Account("4200"), 1, 100_000m, b.Tax("VAT16")), Line(b.Account("4100"), 1, 50_000m, b.Tax("VAT0")));
        var credit = await b.Maker.Post<TradeDocumentResponse>(b.Url("/sales-credit-notes"), new TradeDocumentRequest(customer.Id, new DateOnly(2026, 1, 20),
            [Line(b.Account("4200"), 1, 10_000m, b.Tax("VAT16"))], OriginalDocumentId: invoice.Id), HttpStatusCode.Created);
        await b.Maker.Post<TradeDocumentResponse>(b.Url($"/sales-credit-notes/{credit.Id}/post"), null);

        var supplier = await b.Supplier("S001");
        var bill = await b.Bill(supplier, new DateOnly(2026, 1, 12), "SUP-INV-77", Line(b.Account("6400"), 1, 20_000m, b.Tax("VAT16")));
        await b.Bill(supplier, new DateOnly(2026, 1, 13), "SUP-INV-78", Line(b.Account("6300"), 1, 5_000m, b.Tax("VATEX")));
        // A February invoice stays out of January's return.
        await b.Invoice(customer, new DateOnly(2026, 2, 3), Line(b.Account("4200"), 1, 1_000m, b.Tax("VAT16")));

        // The customer withholds VAT on what it pays; the return claims it as a credit.
        var receipt = await b.Receipt(customer, new DateOnly(2026, 1, 25), b.Account("1110"), null, (invoice.Id, 154_400m));
        Assert.True(receipt.WithholdingAmount > 0);

        var vat = await b.Maker.Get<VatReturn>(b.Url($"/tax/vat-return?{January}"));
        var standard = vat.Sales.Single(l => l.Code == "VAT16");
        Assert.Equal((90_000m, 14_400m), (standard.TaxableValue, standard.Vat));
        Assert.Equal((50_000m, 0m), (vat.Sales.Single(l => l.Code == "VAT0").TaxableValue, vat.Sales.Single(l => l.Code == "VAT0").Vat));
        Assert.Equal(3_200m, vat.InputVat);
        Assert.Equal(5_000m, vat.Purchases.Single(l => l.Treatment == VatTreatment.Exempt).TaxableValue);
        Assert.Equal((14_400m, receipt.WithholdingAmount), (vat.OutputVat, vat.WithholdingVatCredits));
        Assert.Equal(14_400m - 3_200m - receipt.WithholdingAmount, vat.NetVatPayable);
        Assert.Equal((vat.OutputVat, vat.InputVat), (vat.LedgerOutputVat, vat.LedgerInputVat));

        var sales = await b.Maker.Get<List<VatScheduleRow>>(b.Url($"/tax/vat-return/Receivables?{January}"));
        var creditRow = sales.Single(r => r.Type == "Credit note");
        Assert.Equal((-10_000m, -1_600m, invoice.Number), (creditRow.TaxableValue, creditRow.Vat, creditRow.OriginalNumber));

        var purchasesCsv = await b.Maker.GetStringAsync(b.Url($"/tax/vat-return/Payables?{January}&format=csv"));
        Assert.StartsWith("PIN of Supplier,", purchasesCsv);
        Assert.Contains("SUP-INV-77,12/01/2026,Bill,VAT16,20000.00,3200.00", purchasesCsv);

        // A void in February of a January bill is a February adjustment; January is unchanged.
        await b.Checker.Post<TradeDocumentResponse>(b.Url($"/bills/{bill.Id}/void"), new VoidRequest("Duplicate", new DateOnly(2026, 2, 5)));
        Assert.Equal(3_200m, (await b.Maker.Get<VatReturn>(b.Url($"/tax/vat-return?{January}"))).InputVat);
        var february = await b.Maker.Get<VatReturn>(b.Url("/tax/vat-return?from=2026-02-01&to=2026-02-28"));
        Assert.Equal((160m, -3_200m), (february.OutputVat, february.InputVat));
        Assert.Equal((february.OutputVat, february.InputVat), (february.LedgerOutputVat, february.LedgerInputVat));
    }

    [Fact]
    public async Task Withholding_register_tracks_certificates()
    {
        var b = await TemplateBooks.Create(factory);
        var customer = await b.Customer("C001", withholdsVat: true);
        var invoice = await b.Invoice(customer, Jan10, Line(b.Account("4200"), 1, 10_000m, b.Tax("VAT16")));
        await b.Receipt(customer, new DateOnly(2026, 1, 25), b.Account("1110"), null, (invoice.Id, 11_600m));

        var register = await b.Maker.Get<WithholdingRegister>(b.Url($"/tax/withholdings?{January}"));
        var row = register.Rows.Single();
        Assert.Equal((TradeLedger.Receivables, TaxKind.WithholdingVat, 200m, null as string), (row.Ledger, row.Kind, row.BaseAmount, row.CertificateNumber));
        Assert.Equal((200m, 1), (register.DeductedByCustomers, register.MissingCertificates));

        var updated = await b.Maker.Send<WithholdingRow>(HttpMethod.Put, b.Url($"/tax/withholdings/{row.WithholdingId}/certificate"),
            new CertificateRequest("KRAWHV0012345"), HttpStatusCode.OK);
        Assert.Equal("KRAWHV0012345", updated.CertificateNumber);
        Assert.Equal(0, (await b.Maker.Get<WithholdingRegister>(b.Url($"/tax/withholdings?{January}"))).MissingCertificates);
    }

    [Fact]
    public async Task Cash_flow_explains_the_change_in_cash()
    {
        var b = await TemplateBooks.Create(factory);
        static JournalLineRequest Dr(Guid a, decimal x) => new(a, x, 0m);
        static JournalLineRequest Cr(Guid a, decimal x) => new(a, 0m, x);
        await b.Post("capital", Jan10, Dr(b.Account("1110"), 1_000_000m), Cr(b.Account("3100"), 1_000_000m));
        await b.Post("loan", Jan10, Dr(b.Account("1110"), 500_000m), Cr(b.Account("2500"), 500_000m));
        await b.Post("vehicle", Jan10, Dr(b.Account("1510"), 800_000m), Cr(b.Account("1110"), 800_000m));
        await b.Post("depreciation", new DateOnly(2026, 1, 31), Dr(b.Account("6600"), 20_000m), Cr(b.Account("1590"), 20_000m));
        var customer = await b.Customer("C001");
        await b.Invoice(customer, Jan10, Line(b.Account("4200"), 1, 300_000m));
        var supplier = await b.Supplier("S001");
        await b.Bill(supplier, Jan10, "RENT-1", Line(b.Account("6200"), 1, 50_000m));

        var cf = await b.Maker.Get<CashFlowStatement>(b.Url($"/reports/cash-flow?{January}"));
        Assert.Equal(230_000m, cf.ProfitForPeriod);
        Assert.Equal(20_000m, cf.Operating.Single(l => l.Description.StartsWith("Depreciation")).Amount);
        Assert.Equal(-300_000m, cf.Operating.Single(l => l.Description.Contains("receivables")).Amount);
        Assert.Equal(50_000m, cf.Operating.Single(l => l.Description.Contains("payables")).Amount);
        Assert.Equal(0m, cf.NetOperating);
        Assert.Equal(-800_000m, cf.NetInvesting);
        Assert.Equal(1_500_000m, cf.NetFinancing);
        Assert.Equal((0m, 700_000m, 700_000m), (cf.OpeningCash, cf.NetChange, cf.ClosingCash));
        Assert.True(cf.IsReconciled);
    }
}
