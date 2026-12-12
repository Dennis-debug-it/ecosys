using System.Net;
using Ecosys.Finance.Api.Contracts;
using Ecosys.Finance.Domain.Approvals;
using Ecosys.Finance.Domain.Trade;
using Ecosys.Finance.Infrastructure.Reporting;
using Ecosys.Finance.Infrastructure.Services;
using Ecosys.Finance.Infrastructure.Services.Trade;
using static Ecosys.Finance.IntegrationTests.TradeBooks;

namespace Ecosys.Finance.IntegrationTests;

public sealed class PayablesTests(FinanceApiFactory factory) : IClassFixture<FinanceApiFactory>
{
    [Fact]
    public async Task Bill_needs_a_second_person_to_approve_and_a_unique_supplier_number()
    {
        var b = await TemplateBooks.Create(factory);
        var supplier = await b.Supplier("S001");
        var request = new TradeDocumentRequest(supplier.Id, Jan10, [Line(b.Account("6300"), 1, 10_000m, b.Tax("VAT16"))], Reference: "KPLC-7781");

        var draft = await b.Maker.Post<TradeDocumentResponse>(b.Url("/bills"), request, HttpStatusCode.Created);
        Assert.Equal("not_submitted", await b.Checker.Fails(HttpMethod.Post, b.Url($"/bills/{draft.Id}/post"), null, HttpStatusCode.UnprocessableEntity));
        await b.Maker.Post<TradeDocumentResponse>(b.Url($"/bills/{draft.Id}/submit"), null);
        Assert.Equal("segregation_of_duties", await b.Maker.Fails(HttpMethod.Post, b.Url($"/bills/{draft.Id}/post"), null, HttpStatusCode.UnprocessableEntity));

        var bill = await b.Checker.Post<TradeDocumentResponse>(b.Url($"/bills/{draft.Id}/post"), null);
        Assert.Equal("BILL-FY2026-000001", bill.Number);
        Assert.Equal(-11_600m, await b.Net("2100"));
        Assert.Equal(1_600m, await b.Net("1230"));
        Assert.Equal(10_000m, await b.Net("6300"));

        Assert.Equal("duplicate_supplier_reference", await b.Maker.Fails(HttpMethod.Post, b.Url("/bills"),
            request with { Reference = "kplc-7781" }, HttpStatusCode.Conflict));
        Assert.Equal("validation", await b.Maker.Fails(HttpMethod.Post, b.Url("/bills"),
            request with { Reference = null }, HttpStatusCode.BadRequest));
        await b.AssertReconciled("payables");
    }

    [Fact]
    public async Task Payment_deducts_withholding_vat_and_income_tax_and_needs_approval_within_limit()
    {
        var b = await TemplateBooks.Create(factory);
        var c = b.Company;
        await b.Maker.Send<CompanyResponse>(HttpMethod.Put, b.Url("/settings"), new CompanySettingsRequest(c.ReceivablesAccountId, c.PayablesAccountId,
            c.RetainedEarningsAccountId, c.ExchangeGainLossAccountId, c.SuspenseAccountId, c.RoundingAccountId, true, b.Tax("WHVAT2")), HttpStatusCode.OK);
        var supplier = await b.Supplier("S002");
        var bill = await b.Bill(supplier, Jan10, "INV-501", Line(b.Account("6400"), 1, 100_000m, b.Tax("VAT16"), b.Tax("WHT-PROF5")));
        Assert.Equal(116_000m, bill.Total);

        var payment = await b.Maker.Post<SettlementResponse>(b.Url("/payments"), new SettlementRequest(supplier.Id, new DateOnly(2026, 2, 5),
            b.Account("1110"), PaymentMethod.BankTransfer, Allocations: [new AllocationLineRequest(bill.Id, 116_000m)]), HttpStatusCode.Created);
        Assert.Equal((DocumentStatus.Draft, 109_000m, 7_000m), (payment.Status, payment.CashAmount, payment.WithholdingAmount));

        await b.Maker.Post<SettlementResponse>(b.Url($"/payments/{payment.Id}/submit"), null);
        await b.Maker.Put(b.Url("/approval-limits"), new SetApprovalLimitRequest("checker@example.test", ApprovalDocumentType.SupplierPayment, 50_000m));
        Assert.Equal("approval_limit", await b.Checker.Fails(HttpMethod.Post, b.Url($"/payments/{payment.Id}/post"), null, HttpStatusCode.UnprocessableEntity));
        await b.Maker.Put(b.Url("/approval-limits"), new SetApprovalLimitRequest("checker@example.test", ApprovalDocumentType.SupplierPayment, 500_000m));

        var posted = await b.Checker.Post<SettlementResponse>(b.Url($"/payments/{payment.Id}/post"), null);
        Assert.Equal("PAY-FY2026-000001", posted.Number);
        Assert.Equal(0m, await b.Net("2100"));
        Assert.Equal(-109_000m, await b.Net("1110"));
        Assert.Equal(-2_000m, await b.Net("2210"));
        Assert.Equal(-5_000m, await b.Net("2220"));
        Assert.Equal(0m, (await b.Maker.Get<TradeDocumentResponse>(b.Url($"/bills/{bill.Id}"))).Outstanding);
        await b.AssertReconciled("payables");
    }

    [Fact]
    public async Task Bank_detail_change_applies_only_after_another_user_approves()
    {
        var b = await TemplateBooks.Create(factory);
        var supplier = await b.Supplier("S003");
        var change = await b.Maker.Post<BankDetailChangeResponse>(b.Url($"/suppliers/{supplier.Id}/bank-detail-changes"),
            new BankDetailChangeRequest("KCB", "Supplier S003", "1234567890", "01100"), HttpStatusCode.Created);

        Assert.Null((await b.Maker.Get<PartyResponse>(b.Url($"/suppliers/{supplier.Id}"))).BankAccountNumber);
        Assert.Equal("segregation_of_duties", await b.Maker.Fails(HttpMethod.Post,
            b.Url($"/suppliers/{supplier.Id}/bank-detail-changes/{change.Id}/approve"), null, HttpStatusCode.UnprocessableEntity));

        await b.Checker.Post<BankDetailChangeResponse>(b.Url($"/suppliers/{supplier.Id}/bank-detail-changes/{change.Id}/approve"), null);
        Assert.Equal("1234567890", (await b.Maker.Get<PartyResponse>(b.Url($"/suppliers/{supplier.Id}"))).BankAccountNumber);
    }

    [Fact]
    public async Task Payment_run_drafts_one_payment_per_supplier_for_due_bills_only_once()
    {
        var b = await TemplateBooks.Create(factory);
        var first = await b.Supplier("S004");
        var second = await b.Supplier("S005", terms: 90);
        var due1 = await b.Bill(first, Jan10, "A-1", Line(b.Account("6300"), 1, 1_000m));
        var due2 = await b.Bill(first, new DateOnly(2026, 1, 15), "A-2", Line(b.Account("6300"), 1, 2_000m));
        await b.Bill(second, Jan10, "B-1", Line(b.Account("6300"), 1, 5_000m));

        var run = new PaymentRunRequest(b.Account("1110"), new DateOnly(2026, 2, 28), new DateOnly(2026, 2, 28), PaymentMethod.BankTransfer);
        var payments = await b.Maker.Post<List<SettlementResponse>>(b.Url("/payment-runs"), run, HttpStatusCode.Created);
        var payment = Assert.Single(payments);
        Assert.Equal(first.Id, payment.PartyId);
        Assert.Equal(3_000m, payment.CashAmount);
        Assert.Equal(new[] { due1.Id, due2.Id }.Order(), payment.Allocations.Select(a => a.DocumentId).Order());

        // Bills already on a draft payment are not picked up again.
        Assert.Empty(await b.Maker.Post<List<SettlementResponse>>(b.Url("/payment-runs"), run, HttpStatusCode.Created));

        await b.Maker.Post<SettlementResponse>(b.Url($"/payments/{payment.Id}/submit"), null);
        await b.Checker.Post<SettlementResponse>(b.Url($"/payments/{payment.Id}/post"), null);
        var ageing = await b.Maker.Get<AgeingReport>(b.Url("/payables/ageing?asOf=2026-02-28"));
        Assert.Equal((second.Id, 5_000m), (ageing.Rows.Single().PartyId, ageing.Rows.Single().Amounts.Current));
        await b.AssertReconciled("payables");
    }

    [Fact]
    public async Task Supplier_credit_note_is_allocated_to_a_bill()
    {
        var b = await TemplateBooks.Create(factory);
        var supplier = await b.Supplier("S006");
        var bill = await b.Bill(supplier, Jan10, "X-1", Line(b.Account("6300"), 1, 10_000m, b.Tax("VAT16")));

        var draft = await b.Maker.Post<TradeDocumentResponse>(b.Url("/supplier-credit-notes"),
            new TradeDocumentRequest(supplier.Id, new DateOnly(2026, 1, 20), [Line(b.Account("6300"), 1, 1_000m, b.Tax("VAT16"))], Reference: "CN-9"),
            HttpStatusCode.Created);
        await b.Maker.Post<TradeDocumentResponse>(b.Url($"/supplier-credit-notes/{draft.Id}/submit"), null);
        var credit = await b.Checker.Post<TradeDocumentResponse>(b.Url($"/supplier-credit-notes/{draft.Id}/post"), null);
        Assert.Equal(1_160m, credit.Outstanding);

        await b.Maker.Post<AllocationResponse>(b.Url($"/supplier-credit-notes/{credit.Id}/allocations"),
            new AllocateRequest(bill.Id, 1_160m), HttpStatusCode.Created);
        Assert.Equal(10_440m, (await b.Maker.Get<TradeDocumentResponse>(b.Url($"/bills/{bill.Id}"))).Outstanding);
        Assert.Equal(-10_440m, await b.Net("2100"));
        await b.AssertReconciled("payables");
    }
}
