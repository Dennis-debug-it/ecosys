using System.Net;
using System.Net.Http.Headers;
using System.Text;
using Ecosys.Finance.Api.Contracts;
using Ecosys.Finance.Domain.Banking;
using Ecosys.Finance.Domain.Trade;
using Ecosys.Finance.Infrastructure.Services.Banking;
using Ecosys.Finance.Infrastructure.Services.Trade;
using static Ecosys.Finance.IntegrationTests.TradeBooks;

namespace Ecosys.Finance.IntegrationTests;

public sealed class BankingTests(FinanceApiFactory factory) : IClassFixture<FinanceApiFactory>
{
    private static async Task<BankAccountResponse> Bank(TemplateBooks b, string code, string gl, BankAccountKind kind = BankAccountKind.Bank) =>
        await b.Maker.Post<BankAccountResponse>(b.Url("/bank-accounts"),
            new CreateBankAccountRequest(code, $"Account {code}", kind, b.Account(gl), "KCB", "1100223344"), HttpStatusCode.Created);

    private static async Task<StatementImportResponse> Import(TemplateBooks b, BankAccountResponse bank, string csv)
    {
        using var content = new MultipartFormDataContent();
        var file = new ByteArrayContent(Encoding.UTF8.GetBytes(csv));
        file.Headers.ContentType = new MediaTypeHeaderValue("text/csv");
        content.Add(file, "file", "statement.csv");
        using var response = await b.Maker.PostAsync(b.Url($"/bank-accounts/{bank.Id}/statements"), content);
        var text = await response.Content.ReadAsStringAsync();
        Assert.True(response.StatusCode == HttpStatusCode.Created, text);
        return System.Text.Json.JsonSerializer.Deserialize<StatementImportResponse>(text, Api.Json)!;
    }

    [Fact]
    public async Task Transfers_between_currencies_post_the_exchange_difference()
    {
        var b = await TemplateBooks.Create(factory);
        var kes = await Bank(b, "KCB-KES", "1110");
        var usd = await Bank(b, "KCB-USD", "1120");
        Assert.Equal("USD", usd.CurrencyCode);
        await b.Post("opening", Jan10, Books.Dr(b.Account("1120"), 1_000m, "USD", 129m), Books.Cr(b.Account("3100"), 129_000m));

        // USD 500 at 129 leaves the books at 64,500; the bank credits KES 65,000.
        var transfer = await b.Maker.Post<TransferResponse>(b.Url("/transfers"), new TransferRequest(usd.Id, kes.Id, new DateOnly(2026, 2, 1),
            500m, ToAmount: 65_000m, FromRate: 129m, ToRate: 1m), HttpStatusCode.Created);
        Assert.StartsWith("TRF-FY2026-", transfer.Number);
        Assert.Equal(65_000m, await b.Net("1110"));
        Assert.Equal(64_500m, await b.Net("1120"));
        Assert.Equal(-500m, await b.Net("6850"));

        var position = await b.Maker.Get<CashPositionResponse>(b.Url("/bank-accounts/position?asOf=2026-12-31"));
        Assert.Equal(500m, position.Accounts.Single(a => a.Code == "KCB-USD").Balance);
        Assert.Equal(129_500m, position.TotalBase);

        await b.Maker.Post<TransferResponse>(b.Url($"/transfers/{transfer.Id}/void"), new VoidCashRequest("Keyed twice"));
        Assert.Equal(0m, await b.Net("1110"));
        Assert.Equal(0m, await b.Net("6850"));
    }

    [Fact]
    public async Task Statement_import_matches_books_bank_charges_and_reconciles()
    {
        var b = await TemplateBooks.Create(factory);
        var bank = await Bank(b, "KCB", "1110");
        var customer = await b.Customer("C100");
        var supplier = await b.Supplier("S100");
        var invoice = await b.Invoice(customer, Jan10, Line(b.Account("4200"), 1, 50_000m));
        await b.Receipt(customer, new DateOnly(2026, 1, 20), b.Account("1110"), null, (invoice.Id, 50_000m));
        var draft = await b.Maker.Post<SettlementResponse>(b.Url("/payments"), new SettlementRequest(supplier.Id, new DateOnly(2026, 1, 25),
            b.Account("1110"), PaymentMethod.Cheque, 20_000m, Reference: "CHQ 000123"), HttpStatusCode.Created);
        await b.Maker.Post<SettlementResponse>(b.Url($"/payments/{draft.Id}/submit"), null);
        await b.Checker.Post<SettlementResponse>(b.Url($"/payments/{draft.Id}/post"), null);

        // The cheque has not cleared by 31 January; the bank took a charge.
        const string csv = """
            Date,Description,Reference,Money In,Money Out,Balance
            21/01/2026,"Transfer from Customer C100",RCT,"50,000.00",,"50,000.00"
            31/01/2026,Ledger fee,,,350.00,"49,650.00"
            """;
        var import = await Import(b, bank, csv);
        Assert.Equal((2, 0, 1), (import.LineCount, import.DuplicateCount, import.Matched));
        Assert.Equal(0, (await Import(b, bank, csv)).LineCount);

        var fee = (await b.Maker.Get<List<StatementLineResponse>>(b.Url($"/bank-accounts/{bank.Id}/statement-lines?matched=false"))).Single();
        Assert.Equal("unmatched_lines", await b.Maker.Fails(HttpMethod.Post, b.Url($"/bank-accounts/{bank.Id}/reconciliations"),
            new CompleteReconciliationRequest(new DateOnly(2026, 1, 31), 49_650m), HttpStatusCode.UnprocessableEntity));
        await b.Maker.Post<CashbookEntryResponse>(b.Url($"/bank-accounts/{bank.Id}/statement-lines/{fee.Id}/book"),
            new StatementLineEntryRequest(b.Account("6500")), HttpStatusCode.Created);

        var preview = await b.Maker.Get<ReconciliationPreview>(b.Url($"/bank-accounts/{bank.Id}/reconciliation?asOf=2026-01-31&statementBalance=49650"));
        Assert.Equal(29_650m, preview.BookBalance);
        Assert.Equal(20_000m, preview.UnclearedPayments.Single().Amount);
        Assert.Equal(0m, preview.Difference);

        var done = await b.Maker.Post<BankReconciliationResponse>(b.Url($"/bank-accounts/{bank.Id}/reconciliations"),
            new CompleteReconciliationRequest(new DateOnly(2026, 1, 31), 49_650m), HttpStatusCode.Created);
        Assert.Equal(20_000m, done.UnclearedPayments);
        Assert.Equal("period_reconciled", await b.Maker.Fails(HttpMethod.Delete,
            b.Url($"/bank-accounts/{bank.Id}/statement-lines/{fee.Id}/match"), null, HttpStatusCode.UnprocessableEntity));

        // February: the cheque clears and is matched by its reference.
        var february = await Import(b, bank, """
            Date,Description,Reference,Amount,Balance
            2026-02-03,Cheque paid,000123,-20000,29650
            """);
        Assert.Equal(1, february.Matched);
        var next = await b.Maker.Get<ReconciliationPreview>(b.Url($"/bank-accounts/{bank.Id}/reconciliation?asOf=2026-02-28&statementBalance=29650"));
        Assert.Equal((0m, 0), (next.Difference!.Value, next.UnclearedPayments.Count));
    }

    [Fact]
    public async Task Opening_position_carries_items_uncleared_at_cut_over_into_reconciliation()
    {
        var b = await TemplateBooks.Create(factory);
        var bank = await Bank(b, "KCB", "1110");
        var cutOver = new DateOnly(2026, 1, 5);
        await b.Post("opening", new DateOnly(2026, 1, 1), Books.Dr(b.Account("1110"), 500_000m), Books.Cr(b.Account("3100"), 500_000m));
        await b.Post("old-cheque", new DateOnly(2026, 1, 3), Books.Dr(b.Account("6200"), 40_000m), Books.Cr(b.Account("1110"), 40_000m));

        // The books show 460,000 at cut-over; the bank shows 480,000 because cheque 000777 is unpresented
        // and a 20,000 deposit is not yet credited.
        BankOpeningItemRequest[] items =
        [
            new(new DateOnly(2026, 1, 3), "Cheque to landlord", -40_000m, "CHQ 000777"),
            new(new DateOnly(2026, 1, 4), "Deposit, cash sales", 20_000m, "DEP 551"),
        ];
        Assert.Equal("opening_out_of_balance", await b.Maker.Fails(HttpMethod.Put, b.Url($"/bank-accounts/{bank.Id}/opening-position"),
            new SetBankOpeningRequest(cutOver, 470_000m, items), HttpStatusCode.UnprocessableEntity));
        Assert.Equal("validation", await b.Maker.Fails(HttpMethod.Put, b.Url($"/bank-accounts/{bank.Id}/opening-position"),
            new SetBankOpeningRequest(cutOver, 480_000m, [items[0] with { Date = new DateOnly(2026, 1, 6) }, items[1]]), HttpStatusCode.BadRequest));
        var opening = await b.Maker.Send<BankOpeningPositionResponse>(HttpMethod.Put, b.Url($"/bank-accounts/{bank.Id}/opening-position"),
            new SetBankOpeningRequest(cutOver, 480_000m, items), HttpStatusCode.OK);
        Assert.Equal((460_000m, 2), (opening.BookBalance, opening.Items.Count));
        Assert.Equal(opening.Id, (await b.Maker.Get<BankOpeningPositionResponse>(b.Url($"/bank-accounts/{bank.Id}/opening-position"))).Id);

        var atCutOver = await b.Maker.Get<ReconciliationPreview>(b.Url($"/bank-accounts/{bank.Id}/reconciliation?asOf=2026-01-05&statementBalance=480000"));
        Assert.Equal(0m, atCutOver.Difference);
        Assert.Equal(20_000m, atCutOver.UnclearedReceipts.Single().Amount);
        Assert.Equal(40_000m, atCutOver.UnclearedPayments.Single().Amount);

        // January: both items clear, and a new receipt. The line before the cut-over is history the opening balance covers.
        await b.Post("jan-receipt", new DateOnly(2026, 1, 10), Books.Dr(b.Account("1110"), 30_000m), Books.Cr(b.Account("4200"), 30_000m));
        var import = await Import(b, bank, """
            Date,Description,Reference,Amount,Balance
            2026-01-02,Old system item,,100,480000
            2026-01-08,Cash deposit,DEP 551,20000,500000
            2026-01-11,Transfer in,,30000,530000
            2026-01-12,Cheque paid,CHQ 000777,-40000,490000
            """);
        Assert.Equal(3, import.Matched);
        var january = await b.Maker.Get<ReconciliationPreview>(b.Url($"/bank-accounts/{bank.Id}/reconciliation?asOf=2026-01-31&statementBalance=490000"));
        Assert.Equal((490_000m, 0m), (january.BookBalance, january.Difference!.Value));
        Assert.Empty(january.UnclearedReceipts);
        Assert.Empty(january.UnclearedPayments);
        Assert.Empty(january.UnmatchedStatementLines);

        // An opening item can also be matched by hand, and only once.
        var cheque = (await b.Maker.Get<List<StatementLineResponse>>(b.Url($"/bank-accounts/{bank.Id}/statement-lines?matched=true")))
            .Single(l => l.Amount == -40_000m);
        Assert.Equal(opening.Items[0].Id, cheque.MatchedOpeningItemId);
        Assert.Equal("opening_in_use", await b.Maker.Fails(HttpMethod.Put, b.Url($"/bank-accounts/{bank.Id}/opening-position"),
            new SetBankOpeningRequest(cutOver, 480_000m, items), HttpStatusCode.Conflict));
        await b.Maker.Send<StatementLineResponse>(HttpMethod.Delete, b.Url($"/bank-accounts/{bank.Id}/statement-lines/{cheque.Id}/match"), null, HttpStatusCode.OK);
        var deposit = (await b.Maker.Get<List<StatementLineResponse>>(b.Url($"/bank-accounts/{bank.Id}/statement-lines?matched=true")))
            .Single(l => l.Amount == 20_000m);
        Assert.Equal("already_matched", await b.Maker.Fails(HttpMethod.Post, b.Url($"/bank-accounts/{bank.Id}/statement-lines/{cheque.Id}/match"),
            new MatchRequest(null, deposit.MatchedOpeningItemId), HttpStatusCode.Conflict));
        await b.Maker.Post<StatementLineResponse>(b.Url($"/bank-accounts/{bank.Id}/statement-lines/{cheque.Id}/match"),
            new MatchRequest(null, opening.Items[0].Id));

        var done = await b.Maker.Post<BankReconciliationResponse>(b.Url($"/bank-accounts/{bank.Id}/reconciliations"),
            new CompleteReconciliationRequest(new DateOnly(2026, 1, 31), 490_000m), HttpStatusCode.Created);
        Assert.Equal((0m, 0m), (done.UnclearedReceipts, done.UnclearedPayments));
        Assert.Equal("already_reconciled", await b.Maker.Fails(HttpMethod.Put, b.Url($"/bank-accounts/{bank.Id}/opening-position"),
            new SetBankOpeningRequest(cutOver, 480_000m, items), HttpStatusCode.Conflict));
    }

    [Fact]
    public async Task Cashbook_entry_adds_vat_and_rejects_control_accounts()
    {
        var b = await TemplateBooks.Create(factory);
        var petty = await Bank(b, "PETTY", "1110", BankAccountKind.PettyCash);
        var entry = await b.Maker.Post<CashbookEntryResponse>(b.Url("/cashbook-entries"), new CashbookEntryRequest(petty.Id, CashDirection.Payment,
            Jan10, "Stationery", [new CashbookLineRequest(b.Account("6300"), "Printer paper", 1_000m, b.Tax("VAT16"))]), HttpStatusCode.Created);
        Assert.Equal(1_160m, entry.Total);
        Assert.Equal(-1_160m, await b.Net("1110"));
        Assert.Equal(160m, await b.Net("1230"));

        Assert.Equal("control_account", await b.Maker.Fails(HttpMethod.Post, b.Url("/cashbook-entries"), new CashbookEntryRequest(petty.Id,
            CashDirection.Receipt, Jan10, "x", [new CashbookLineRequest(b.Account("1200"), "x", 10m)]), HttpStatusCode.UnprocessableEntity));
    }

    [Fact]
    public async Task Mpesa_confirmation_receipts_by_invoice_number_and_suspends_unknown_accounts()
    {
        var b = await TemplateBooks.Create(factory);
        var mpesa = await Bank(b, "PAYBILL", "1130", BankAccountKind.MobileMoney);
        var endpoint = await b.Maker.Post<MpesaEndpointResponse>(b.Url("/mpesa/endpoints"), new RegisterMpesaRequest(mpesa.Id, Random.Shared.Next(100000, 999999).ToString()),
            HttpStatusCode.Created);
        var confirmation = new Uri(endpoint.ConfirmationUrl!).PathAndQuery;
        var anonymous = factory.CreateClient();

        var customer = await b.Customer("C200");
        var invoice = await b.Invoice(customer, Jan10, Line(b.Account("4200"), 1, 3_000m, b.Tax("VAT16")));
        object Callback(string id, string amount, string reference) => new
        {
            TransactionType = "Pay Bill", TransID = id, TransTime = "20260115143000", TransAmount = amount, BusinessShortCode = endpoint.ShortCode,
            BillRefNumber = reference, MSISDN = "254712345678", FirstName = "Jane", LastName = "Wanjiru",
        };

        var ack = await anonymous.Post<MpesaAck>(confirmation, Callback("SAF1A2B3C4", "3480.00", invoice.Number!.ToLowerInvariant()));
        Assert.Equal(0, ack.ResultCode);
        await anonymous.Post<MpesaAck>(confirmation, Callback("SAF1A2B3C4", "3480.00", invoice.Number!));
        await anonymous.Post<MpesaAck>(confirmation, Callback("SAF9Z8Y7X6", "1200.00", "UNKNOWN-REF"));
        await anonymous.Fails(HttpMethod.Post, "/api/v1/mpesa/c2b/not-the-secret/confirmation", Callback("X", "1", "x"), HttpStatusCode.NotFound);

        var transactions = await b.Maker.Get<List<MpesaTransactionResponse>>(b.Url("/mpesa/transactions"));
        Assert.Equal(2, transactions.Count);
        var receipted = transactions.Single(t => t.TransId == "SAF1A2B3C4");
        Assert.Equal((MpesaStatus.Receipted, customer.Id, "2547*****678"), (receipted.Status, receipted.CustomerId, receipted.Msisdn));
        Assert.Equal(0m, (await b.Maker.Get<TradeDocumentResponse>(b.Url($"/sales-invoices/{invoice.Id}"))).Outstanding);
        Assert.Equal(4_680m, await b.Net("1130"));
        Assert.Equal(-1_200m, await b.Net("2900"));

        var suspense = (await b.Maker.Get<List<MpesaTransactionResponse>>(b.Url("/mpesa/transactions?status=Suspense"))).Single();
        var assigned = await b.Maker.Post<MpesaTransactionResponse>(b.Url($"/mpesa/transactions/{suspense.Id}/assign"), new AssignMpesaRequest(customer.Id));
        Assert.Equal(MpesaStatus.Assigned, assigned.Status);
        Assert.Equal(0m, await b.Net("2900"));
        Assert.Equal(4_680m, await b.Net("1130"));
        Assert.Equal(-1_200m, await b.Net("1200"));
        await b.AssertReconciled("receivables");

        // The M-Pesa statement: the receipts match by transaction id; the suspense entry and its reversal cancel out.
        var import = await Import(b, mpesa, """
            Receipt No.,Completion Time,Details,Transaction Status,Paid In,Withdrawn,Balance
            SAF1A2B3C4,2026-01-15 14:30:00,Pay Bill from 254712***678,Completed,3480.00,,3480.00
            SAF9Z8Y7X6,2026-01-15 14:31:00,Pay Bill from 254712***678,Completed,1200.00,,4680.00
            """);
        Assert.Equal(2, import.Matched);
        var rec = await b.Maker.Get<ReconciliationPreview>(b.Url($"/bank-accounts/{mpesa.Id}/reconciliation?asOf=2026-01-31&statementBalance=4680"));
        Assert.Equal((0m, 0, 0), (rec.Difference!.Value, rec.UnclearedReceipts.Count, rec.UnclearedPayments.Count));
    }
}
