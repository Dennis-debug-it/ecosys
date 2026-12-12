using System.Net;
using Ecosys.Finance.Api.Auth;
using Ecosys.Finance.Api.Contracts;
using Ecosys.Finance.Domain.Trade;
using Ecosys.Finance.Infrastructure.Reporting;
using Ecosys.Finance.Infrastructure.Services;
using Ecosys.Finance.Infrastructure.Services.Trade;
using static Ecosys.Finance.IntegrationTests.TradeBooks;

namespace Ecosys.Finance.IntegrationTests;

public sealed class ReceivablesTests(FinanceApiFactory factory) : IClassFixture<FinanceApiFactory>
{
    [Fact]
    public async Task Invoice_posts_vat_per_line_and_receipt_records_withholding_vat()
    {
        var b = await TemplateBooks.Create(factory);
        var customer = await b.Customer("C001", withholdsVat: true);

        var invoice = await b.Invoice(customer, Jan10,
            Line(b.Account("4200"), 10, 1_000m, b.Tax("VAT16")),
            Line(b.Account("4100"), 1, 5_000m, b.Tax("VAT0")));

        Assert.Equal(("INV-FY2026-000001", DocumentStatus.Posted), (invoice.Number, invoice.Status));
        Assert.Equal((15_000m, 1_600m, 16_600m), (invoice.NetAmount, invoice.TaxAmount, invoice.Total));
        Assert.Equal(new DateOnly(2026, 2, 9), invoice.DueDate);
        Assert.Equal(16_600m, await b.Net("1200"));
        Assert.Equal(-1_600m, await b.Net("2200"));

        // The customer is a withholding VAT agent: 2% of the standard-rated 10,000 is withheld by default.
        var receipt = await b.Receipt(customer, new DateOnly(2026, 2, 1), b.Account("1110"), null, (invoice.Id, 16_600m));
        Assert.Equal(("RCT-FY2026-000001", 16_400m, 200m), (receipt.Number, receipt.CashAmount, receipt.WithholdingAmount));
        Assert.Equal(b.Tax("WHVAT2"), receipt.Withholdings.Single().TaxCodeId);

        Assert.Equal(0m, (await b.Maker.Get<TradeDocumentResponse>(b.Url($"/sales-invoices/{invoice.Id}"))).Outstanding);
        Assert.Equal(0m, await b.Net("1200"));
        Assert.Equal(16_400m, await b.Net("1110"));
        Assert.Equal(200m, await b.Net("1210"));
        await b.AssertReconciled("receivables");
    }

    [Fact]
    public async Task Ageing_and_statement_show_partial_settlement_as_at_any_date()
    {
        var b = await TemplateBooks.Create(factory);
        var customer = await b.Customer("C002");
        var invoice = await b.Invoice(customer, Jan10, Line(b.Account("4200"), 1, 10_000m, b.Tax("VAT16")));
        var receipt = await b.Receipt(customer, new DateOnly(2026, 3, 1), b.Account("1110"), 5_000m);

        var ageing = await b.Maker.Get<AgeingReport>(b.Url("/receivables/ageing?asOf=2026-04-01"));
        var row = ageing.Rows.Single();
        Assert.Equal((11_600m, 5_000m, 6_600m), (row.Amounts.Days31To60, row.Amounts.Unapplied, row.Amounts.Balance));
        await b.AssertReconciled("receivables");

        await b.Maker.Post<AllocationResponse>(b.Url($"/receipts/{receipt.Id}/allocations"),
            new AllocateRequest(invoice.Id, 5_000m), HttpStatusCode.Created);

        ageing = await b.Maker.Get<AgeingReport>(b.Url("/receivables/ageing?asOf=2026-04-01"));
        Assert.Equal((6_600m, 0m), (ageing.Rows.Single().Amounts.Days31To60, ageing.Rows.Single().Amounts.Unapplied));
        // Before the receipt the whole invoice was open, and in an earlier bucket.
        ageing = await b.Maker.Get<AgeingReport>(b.Url("/receivables/ageing?asOf=2026-02-20"));
        Assert.Equal(11_600m, ageing.Rows.Single().Amounts.Days1To30);

        var statement = await b.Maker.Get<PartyStatement>(b.Url($"/customers/{customer.Id}/statement?from=2026-02-01&to=2026-04-30"));
        Assert.Equal(11_600m, statement.OpeningBalance);
        Assert.Equal(5_000m, statement.Lines.Single().Credit);
        Assert.Equal(6_600m, statement.ClosingBalance);
        Assert.Equal(6_600m, statement.Ageing.Balance);
        await b.AssertReconciled("receivables");
    }

    [Fact]
    public async Task Credit_note_corrects_its_invoice_and_cannot_exceed_it()
    {
        var b = await TemplateBooks.Create(factory);
        var customer = await b.Customer("C003");
        var invoice = await b.Invoice(customer, Jan10, Line(b.Account("4200"), 1, 10_000m, b.Tax("VAT16")));

        var noOriginal = await b.Maker.Fails(HttpMethod.Post, b.Url("/sales-credit-notes"),
            new TradeDocumentRequest(customer.Id, Jan10, [Line(b.Account("4200"), 1, 1_000m)]), HttpStatusCode.BadRequest);
        Assert.Equal("validation", noOriginal);

        var credit = await b.Maker.Post<TradeDocumentResponse>(b.Url("/sales-credit-notes"),
            new TradeDocumentRequest(customer.Id, new DateOnly(2026, 1, 20), [Line(b.Account("4200"), 1, 2_500m, b.Tax("VAT16"))],
                OriginalDocumentId: invoice.Id), HttpStatusCode.Created);
        credit = await b.Maker.Post<TradeDocumentResponse>(b.Url($"/sales-credit-notes/{credit.Id}/post"), null);
        Assert.Equal(("SCN-FY2026-000001", 2_900m), (credit.Number, credit.Total));
        Assert.Equal(0m, credit.Outstanding);
        Assert.Equal(8_700m, (await b.Maker.Get<TradeDocumentResponse>(b.Url($"/sales-invoices/{invoice.Id}"))).Outstanding);
        Assert.Equal(8_700m, await b.Net("1200"));
        Assert.Equal(-1_200m, await b.Net("2200"));

        var tooMuch = await b.Maker.Post<TradeDocumentResponse>(b.Url("/sales-credit-notes"),
            new TradeDocumentRequest(customer.Id, Jan10, [Line(b.Account("4200"), 1, 8_000m, b.Tax("VAT16"))], OriginalDocumentId: invoice.Id),
            HttpStatusCode.Created);
        Assert.Equal("credit_exceeds_original",
            await b.Maker.Fails(HttpMethod.Post, b.Url($"/sales-credit-notes/{tooMuch.Id}/post"), null, HttpStatusCode.UnprocessableEntity));
        await b.AssertReconciled("receivables");
    }

    [Fact]
    public async Task Void_needs_allocations_reversed_first_and_posts_a_reversal()
    {
        var b = await TemplateBooks.Create(factory);
        var customer = await b.Customer("C004");
        var invoice = await b.Invoice(customer, Jan10, Line(b.Account("4200"), 1, 1_000m));
        var receipt = await b.Receipt(customer, Jan10, b.Account("1130"), null, (invoice.Id, 1_000m));

        Assert.Equal("has_allocations", await b.Maker.Fails(HttpMethod.Post, b.Url($"/sales-invoices/{invoice.Id}/void"),
            new VoidRequest("Wrong customer"), HttpStatusCode.UnprocessableEntity));

        var allocation = (await b.Maker.Get<List<AllocationResponse>>(b.Url($"/receipts/{receipt.Id}/allocations"))).Single();
        await b.Maker.Post<AllocationResponse>(b.Url($"/receivables/allocations/{allocation.Id}/reverse"), new ReverseAllocationRequest());
        var voided = await b.Maker.Post<TradeDocumentResponse>(b.Url($"/sales-invoices/{invoice.Id}/void"), new VoidRequest("Wrong customer"));
        await b.Maker.Post<SettlementResponse>(b.Url($"/receipts/{receipt.Id}/void"), new VoidRequest("Wrong customer"));

        Assert.Equal(DocumentStatus.Voided, voided.Status);
        Assert.Equal(0m, await b.Net("1200"));
        Assert.Equal(0m, await b.Net("4200"));
        Assert.Equal(0m, await b.Net("1130"));
        // Sub-ledger journals cannot be reversed directly in the general ledger.
        Assert.Equal("subledger_journal", await b.Maker.Fails(HttpMethod.Post, b.Url($"/journals/{invoice.JournalId}/reverse"),
            new ReverseJournalRequest(Jan10, "x"), HttpStatusCode.UnprocessableEntity));
        await b.AssertReconciled("receivables");
    }

    [Fact]
    public async Task Credit_limit_blocks_invoice_unless_overridden_with_permission()
    {
        var b = await TemplateBooks.Create(factory);
        var customer = await b.Customer("C005", creditLimit: 10_000m);
        var draft = await b.Maker.Post<TradeDocumentResponse>(b.Url("/sales-invoices"),
            new TradeDocumentRequest(customer.Id, Jan10, [Line(b.Account("4200"), 1, 10_000m, b.Tax("VAT16"))]), HttpStatusCode.Created);

        Assert.Equal("credit_limit_exceeded",
            await b.Maker.Fails(HttpMethod.Post, b.Url($"/sales-invoices/{draft.Id}/post"), null, HttpStatusCode.UnprocessableEntity));

        var clerk = factory.ClientFor(b.TenantId, "clerk@example.test", Permissions.ReceivablesManage, Permissions.LedgerView);
        await clerk.Fails(HttpMethod.Post, b.Url($"/sales-invoices/{draft.Id}/post?overrideCreditLimit=true"), null, HttpStatusCode.Forbidden);

        var posted = await b.Maker.Post<TradeDocumentResponse>(b.Url($"/sales-invoices/{draft.Id}/post?overrideCreditLimit=true"), null);
        Assert.Equal(DocumentStatus.Posted, posted.Status);
    }

    [Fact]
    public async Task Foreign_currency_receipt_posts_realised_exchange_difference()
    {
        var b = await TemplateBooks.Create(factory);
        var customer = await b.Customer("USD01", "USD");
        var draft = await b.Maker.Post<TradeDocumentResponse>(b.Url("/sales-invoices"),
            new TradeDocumentRequest(customer.Id, Jan10, [Line(b.Account("4200"), 1, 1_000m)], ExchangeRate: 130m), HttpStatusCode.Created);
        var invoice = await b.Maker.Post<TradeDocumentResponse>(b.Url($"/sales-invoices/{draft.Id}/post"), null);
        Assert.Equal(130_000m, invoice.BaseTotal);

        var receipt = await b.Maker.Post<SettlementResponse>(b.Url("/receipts"), new SettlementRequest(customer.Id, new DateOnly(2026, 2, 15),
            b.Account("1120"), PaymentMethod.BankTransfer, ExchangeRate: 128m, Allocations: [new AllocationLineRequest(invoice.Id, 1_000m)]),
            HttpStatusCode.Created);

        var allocation = (await b.Maker.Get<List<AllocationResponse>>(b.Url($"/receipts/{receipt.Id}/allocations"))).Single();
        Assert.Equal(2_000m, allocation.ExchangeDifference);
        Assert.NotNull(allocation.ExchangeJournalId);
        Assert.Equal(0m, await b.Net("1200"));
        Assert.Equal(128_000m, await b.Net("1120"));
        Assert.Equal(2_000m, await b.Net("6850"));
        await b.AssertReconciled("receivables");

        // A KES bank account cannot take a USD receipt.
        Assert.Equal("validation", await b.Maker.Fails(HttpMethod.Post, b.Url("/receipts"),
            new SettlementRequest(customer.Id, Jan10, b.Account("1110"), PaymentMethod.BankTransfer, 10m, 130m), HttpStatusCode.BadRequest));
    }

    [Fact]
    public async Task Posting_twice_at_once_posts_once()
    {
        var b = await TemplateBooks.Create(factory);
        var customer = await b.Customer("C006");
        var draft = await b.Maker.Post<TradeDocumentResponse>(b.Url("/sales-invoices"),
            new TradeDocumentRequest(customer.Id, Jan10, [Line(b.Account("4200"), 1, 1_000m)]), HttpStatusCode.Created);

        var responses = await Task.WhenAll(Enumerable.Range(0, 5).Select(_ => b.Maker.PostAsync(b.Url($"/sales-invoices/{draft.Id}/post"), null)));
        Assert.Single(responses, r => r.StatusCode == HttpStatusCode.OK);
        Assert.All(responses.Where(r => r.StatusCode != HttpStatusCode.OK), r => Assert.Equal(HttpStatusCode.Conflict, r.StatusCode));
        Assert.Equal(1_000m, await b.Net("1200"));
    }
}
