using System.Net;
using System.Net.Http.Headers;
using System.Text;
using Ecosys.Finance.Api.Contracts;
using Ecosys.Finance.Api.Controllers;
using Ecosys.Finance.Domain.Migration;
using Ecosys.Finance.Domain.Trade;
using Ecosys.Finance.Infrastructure.Reporting;
using Ecosys.Finance.Infrastructure.Services.Trade;
using static Ecosys.Finance.IntegrationTests.TradeBooks;

namespace Ecosys.Finance.IntegrationTests;

public sealed class MigrationImportTests(FinanceApiFactory factory) : IClassFixture<FinanceApiFactory>
{
    private const string Opening = "2026-01-01";

    [Fact]
    public async Task Full_migration_brings_over_masters_open_items_and_a_reconciled_opening_balance()
    {
        var b = await TemplateBooks.Create(factory);

        await Commit(b, ImportKind.Accounts, """
            code,name,type,parent_code,category
            1150,Bank - Equity savings,Asset,1100,CashAndBank
            6630,Staff training,Expense,6000,OperatingExpense
            """, "2 accounts.");
        await Commit(b, ImportKind.Customers, """
            code,name,currency,payment_terms_days,tax_pin,credit_limit,withholding_vat_code
            C100,"Acacia Hotels, Nanyuki",KES,30,P051234567B,500000,WHVAT2
            C200,Baobab Exports,USD,45,,,
            """, "2 customers.");
        await Commit(b, ImportKind.Suppliers, """
            code,name,payment_terms_days,withholding_tax_code
            S100,Cedar Consultants,14,WHT-PROF5
            """, "1 supplier.");

        var receivables = await Commit(b, ImportKind.OpenReceivables, """
            party_code,number,date,due_date,amount,exchange_rate,reference
            C100,OLD-INV-0451,15/11/2025,15/12/2025,"116,000.00",,PO-77
            C100,OLD-CN-0012,01/12/2025,,-16000,,
            C200,OLD-INV-0460,10/12/2025,,1000,129.5,
            """);
        Assert.Contains("2 invoices and 1 credit note, posted on 2026-01-01.", receivables.Summary);
        Assert.Contains("Control account 1200: 229,500.00 debit KES.", receivables.Summary);
        await Commit(b, ImportKind.OpenPayables, """
            party_code,number,date,amount,reference
            S100,OLD-BILL-0090,20/12/2025,58000,CC-889
            """);

        var tb = await Commit(b, ImportKind.OpeningBalances, """
            account_code,debit,credit,foreign_amount
            1110,500000,,
            1120,258000,,2000
            1200,229500,,
            1510,1200000,,
            2100,,58000,
            2200,,40000,
            3100,,100000,
            3200,,1989500,
            """);
        Assert.Contains("Control account 1200: 229,500.00 debit, matching its open items.", tb.Summary);

        // The ledger agrees with the old system, and the clearing account is empty.
        var trial = await b.Maker.Get<TrialBalance>(b.Url($"/reports/trial-balance?asOf={Opening}"));
        Assert.True(trial.IsBalanced);
        Assert.Equal(2_187_500m, trial.TotalDebit);
        Assert.Equal((500_000m, 258_000m, 229_500m, -58_000m, -1_989_500m, 0m),
            (await b.Net("1110", Opening), await b.Net("1120", Opening), await b.Net("1200", Opening), await b.Net("2100", Opening),
             await b.Net("3200", Opening), await b.Net("2900", Opening)));
        await b.AssertReconciled("receivables", Opening);
        await b.AssertReconciled("payables", Opening);

        // Open items keep their numbers and dates, so ageing continues from the old system.
        var ageing = await b.Maker.Get<AgeingReport>(b.Url($"/receivables/ageing?asOf={Opening}"));
        var acacia = ageing.Rows.Single(r => r.Code == "C100");
        Assert.Equal((116_000m, 16_000m), (acacia.Amounts.Days1To30, acacia.Amounts.Unapplied));

        // They settle like any other document.
        var customers = await b.Maker.Get<List<PartyResponse>>(b.Url("/customers"));
        var c100 = customers.Single(c => c.Code == "C100");
        Assert.Equal((500_000m, b.Tax("WHVAT2")), (c100.CreditLimit, c100.WithholdingVatTaxCodeId));
        var invoices = await b.Maker.Get<PagedResponse<TradeDocumentResponse>>(b.Url($"/sales-invoices?partyId={c100.Id}"));
        var old = invoices.Items.Single(d => d.Number == "OLD-INV-0451");
        Assert.Equal((DocumentStatus.Posted, receivables.Id, new DateOnly(2025, 12, 15)), (old.Status, old.ImportBatchId, old.DueDate));
        Assert.Equal(Domain.Tax.EtimsStatus.NotRequired, old.EtimsStatus);
        await b.Receipt(c100, new DateOnly(2026, 1, 20), b.Account("1110"), 116_000m, (old.Id, 116_000m));
        Assert.Equal(113_500m, await b.Net("1200"));
        await b.AssertReconciled("receivables");

        // The first cash flow starts from the migrated balances; they are not cash flows of January.
        var cash = await b.Maker.Get<CashFlowStatement>(b.Url("/reports/cash-flow?from=2026-01-01&to=2026-01-31"));
        Assert.Equal((758_000m, 116_000m, 874_000m), (cash.OpeningCash, cash.NetChange, cash.ClosingCash));
        Assert.True(cash.IsReconciled);
        Assert.Empty(cash.Financing);
        Assert.Equal([("Profit for the period", 0m), ("(Increase) or decrease in trade and other receivables", 116_000m)],
            cash.Operating.Select(l => (l.Description, l.Amount)));

        // Opening balances go in once.
        var again = await Upload(b, ImportKind.OpeningBalances, "account_code,debit,credit\n1110,1,\n3100,,1\n");
        Assert.Equal(ImportStatus.Invalid, again.Status);
        Assert.Contains("already been imported", again.Errors.Single());
    }

    [Fact]
    public async Task Invalid_file_writes_nothing_and_lists_every_bad_row()
    {
        var b = await TemplateBooks.Create(factory);
        var batch = await Upload(b, ImportKind.Customers, """
            code,name,payment_terms_days,control_account_code
            C1,Good customer,30,
            C2,Bad terms,thirty,
            C1,Duplicate code,30,
            C3,Unknown control,30,9999
            """);

        Assert.Equal((ImportStatus.Invalid, 4), (batch.Status, batch.RowCount));
        Assert.Equal(3, batch.Errors.Count);
        Assert.StartsWith("Row 3: payment_terms_days", batch.Errors[0]);
        Assert.StartsWith("Row 4: ", batch.Errors[1]);
        Assert.StartsWith("Row 5: Account 9999", batch.Errors[2]);
        Assert.Empty(await b.Maker.Get<List<PartyResponse>>(b.Url("/customers")));
        Assert.Equal("import_not_validated", await b.Maker.Fails(HttpMethod.Post, b.Url($"/imports/{batch.Id}/commit"), null, HttpStatusCode.Conflict));

        var discarded = await b.Maker.Post<ImportBatchResponse>(b.Url($"/imports/{batch.Id}/discard"), null);
        Assert.Equal(ImportStatus.Discarded, discarded.Status);

        var badHeader = await Upload(b, ImportKind.Customers, "code,nmae\nC1,Typo\n");
        Assert.Contains("Missing columns: name", badHeader.Errors.Single());
    }

    [Fact]
    public async Task Opening_balance_must_balance_and_agree_with_open_items()
    {
        var b = await TemplateBooks.Create(factory);
        await Commit(b, ImportKind.Customers, "code,name\nC1,Customer one\n");
        await Commit(b, ImportKind.OpenReceivables, "party_code,number,date,amount\nC1,OLD-1,2025-12-01,10000\n");

        var unbalanced = await Upload(b, ImportKind.OpeningBalances, "account_code,debit,credit\n1110,5000,\n3100,,4000\n");
        Assert.Contains("does not balance", unbalanced.Errors.Single());

        var disagrees = await Upload(b, ImportKind.OpeningBalances, "account_code,debit,credit\n1200,12000,\n3100,,12000\n");
        Assert.Contains("Control account 1200 is 12,000.00 debit in the trial balance, but its open items total 10,000.00 debit", disagrees.Errors.Single());

        var missingControl = await Upload(b, ImportKind.OpeningBalances, "account_code,debit,credit\n1110,10000,\n3100,,10000\n");
        Assert.Contains("Control account 1200 is nil", missingControl.Errors.Single());

        // Nothing was posted by the failed attempts.
        Assert.Equal(10_000m, await b.Net("1200", Opening));
        Assert.Equal(-10_000m, await b.Net("2900", Opening));
    }

    [Fact]
    public async Task Commit_checks_the_file_again_against_the_current_books()
    {
        var b = await TemplateBooks.Create(factory);
        var batch = await Upload(b, ImportKind.Suppliers, "code,name\nS1,Supplier one\nS2,Supplier two\n");
        Assert.Equal(ImportStatus.Validated, batch.Status);

        await b.Supplier("S2");
        Assert.Equal("import_invalid", await b.Maker.Fails(HttpMethod.Post, b.Url($"/imports/{batch.Id}/commit"), null, HttpStatusCode.UnprocessableEntity));

        var after = await b.Maker.Get<ImportBatchResponse>(b.Url($"/imports/{batch.Id}"));
        Assert.Equal(ImportStatus.Invalid, after.Status);
        Assert.StartsWith("Row 3: ", after.Errors.Single());
        Assert.DoesNotContain(await b.Maker.Get<List<PartyResponse>>(b.Url("/suppliers")), s => s.Code == "S1");
    }

    [Fact]
    public async Task Templates_list_the_columns_and_the_permission_is_required()
    {
        var b = await TemplateBooks.Create(factory);
        var template = await b.Maker.GetStringAsync(b.Url("/imports/templates/OpenPayables"));
        Assert.StartsWith("party_code,number,date,amount,due_date,exchange_rate,reference,description", template);

        var clerk = factory.ClientFor(b.TenantId, "clerk@example.test", Ecosys.Finance.Api.Auth.Permissions.LedgerView);
        using var response = await clerk.GetAsync(b.Url("/imports"));
        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
    }

    [Fact]
    public async Task Monthly_history_gives_comparatives_and_the_opening_balances_post_only_the_difference()
    {
        var b = await TemplateBooks.Create(factory);
        await b.Maker.Post<FiscalYearResponse>(b.Url("/fiscal-years"),
            new Ecosys.Finance.Infrastructure.Services.CreateFiscalYearRequest("FY2025", new DateOnly(2025, 1, 1), new DateOnly(2025, 12, 31)),
            HttpStatusCode.Created);

        var unbalanced = await Upload(b, ImportKind.MonthlyHistory, """
            period,account_code,debit,credit
            2025-11,1110,100,
            2025-11,4200,,90
            """);
        Assert.Contains("Period 2025-11 does not balance: debits less credits is 10.00.", unbalanced.Errors);

        await Commit(b, ImportKind.MonthlyHistory, """
            period,account_code,debit,credit,foreign_amount
            2025-11,1110,300000,,
            2025-11,1200,116000,,
            2025-11,4200,,200000,
            2025-11,2200,,16000,
            2025-11,3100,,200000,
            2025-12,6200,50000,,
            2025-12,1110,,50000,
            2025-12,1120,129500,,1000
            2025-12,4100,,129500,
            """, "2 months of history, 2025-11 to 2025-12, 9 lines.");
        // Comparatives: last year's profit by month is in the ledger, and control movements wait in suspense.
        var november = await b.Maker.Get<ProfitAndLoss>(b.Url("/reports/profit-and-loss?from=2025-11-01&to=2025-11-30"));
        Assert.Equal(200_000m, november.ProfitForPeriod);
        Assert.Equal(116_000m, await b.Net("2900", "2025-12-31"));
        var again = await Upload(b, ImportKind.MonthlyHistory, "period,account_code,debit,credit\n2025-12,6200,1,\n2025-12,1110,,1\n");
        Assert.Contains("History for 2025-12 was already imported.", again.Errors);

        await Commit(b, ImportKind.Customers, "code,name\nC100,Acacia Hotels\n");
        await Commit(b, ImportKind.OpenReceivables, """
            party_code,number,date,amount
            C100,OLD-INV-0451,15/11/2025,116000
            """);
        // Go-live balances: the bank moved since the last history month, the USD account was revalued, and last
        // year's profit (279,500) is in retained earnings.
        await Commit(b, ImportKind.OpeningBalances, """
            account_code,debit,credit,foreign_amount
            1110,260000,,
            1120,260000,,2000
            1200,116000,,
            2200,,16000,
            3100,,200000,
            3200,,279500,
            2300,,140500,
            """);

        Assert.Equal((260_000m, 260_000m, 116_000m, -279_500m, -140_500m, 0m),
            (await b.Net("1110", Opening), await b.Net("1120", Opening), await b.Net("1200", Opening),
             await b.Net("3200", Opening) + await b.Net("4100", "2025-12-31") + await b.Net("4200", "2025-12-31") + await b.Net("6200", "2025-12-31"),
             await b.Net("2300", Opening), await b.Net("2900", Opening)));
        var bank = await b.Maker.Get<AccountLedger>(b.Url($"/accounts/{b.Account("1120")}/ledger?from=2025-01-01&to={Opening}"));
        Assert.Equal(2_000m, bank.Lines.Sum(l => l.Debit - l.Credit));
        // 2026 profit starts at nil: history stays in 2025.
        Assert.Equal(0m, (await b.Maker.Get<ProfitAndLoss>(b.Url($"/reports/profit-and-loss?from={Opening}&to=2026-01-31"))).ProfitForPeriod);
        await b.AssertReconciled("receivables", Opening);

        var late = await Upload(b, ImportKind.MonthlyHistory, "period,account_code,debit,credit\n2025-10,6200,1,\n2025-10,1110,,1\n");
        Assert.Contains("already imported on 2026-01-01", string.Join(" ", late.Errors));
    }

    private static async Task<ImportBatchResponse> Upload(TemplateBooks b, ImportKind kind, string csv)
    {
        using var content = new MultipartFormDataContent();
        var file = new ByteArrayContent(Encoding.UTF8.GetBytes(csv.Replace("\r\n", "\n")));
        file.Headers.ContentType = new MediaTypeHeaderValue("text/csv");
        content.Add(file, "file", $"{kind}.csv");
        var date = kind.NeedsOpeningDate() ? $"&openingDate={Opening}" : "";
        using var response = await b.Maker.PostAsync(b.Url($"/imports?kind={kind}{date}"), content);
        var text = await response.Content.ReadAsStringAsync();
        Assert.True(response.StatusCode == HttpStatusCode.Created, text);
        return System.Text.Json.JsonSerializer.Deserialize<ImportBatchResponse>(text, Api.Json)!;
    }

    private static async Task<ImportBatchResponse> Commit(TemplateBooks b, ImportKind kind, string csv, string? summary = null)
    {
        var batch = await Upload(b, kind, csv);
        Assert.True(batch.Status == ImportStatus.Validated, string.Join(" | ", batch.Errors));
        if (summary is not null) Assert.Contains(summary, batch.Summary);
        var committed = await b.Maker.Post<ImportBatchResponse>(b.Url($"/imports/{batch.Id}/commit"), null);
        Assert.Equal(ImportStatus.Committed, committed.Status);
        return committed;
    }
}
