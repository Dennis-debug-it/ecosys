using System.IO.Compression;
using System.Net;
using System.Net.Http.Headers;
using System.Text;
using Ecosys.Finance.Api.Contracts;
using Ecosys.Finance.Api.Controllers;
using Ecosys.Finance.Domain.Banking;
using Ecosys.Finance.Domain.Budgets;
using Ecosys.Finance.Domain.Dimensions;
using Ecosys.Finance.Domain.Ledger;
using Ecosys.Finance.Domain.Trade;
using Ecosys.Finance.Infrastructure.Reporting;
using Ecosys.Finance.Infrastructure.Services;
using Ecosys.Finance.Infrastructure.Services.Banking;
using Ecosys.Finance.Infrastructure.Services.Planning;
using Ecosys.Finance.Infrastructure.Services.Trade;
using static Ecosys.Finance.IntegrationTests.TradeBooks;

namespace Ecosys.Finance.IntegrationTests;

public sealed class GapsReportsTests(FinanceApiFactory factory) : IClassFixture<FinanceApiFactory>
{
    private static readonly DateOnly Jan15 = new(2026, 1, 15);

    private static JournalLineRequest Dr(Guid account, decimal amount, Guid? project = null, Guid? costCentre = null) =>
        new(account, amount, 0m, ProjectId: project, CostCentreId: costCentre);

    private static JournalLineRequest Cr(Guid account, decimal amount) => new(account, 0m, amount);

    private static async Task SetCostType(TemplateBooks b, string code, CostType type)
    {
        var account = b.Accounts[code];
        await b.Maker.Put(b.Url($"/accounts/{account.Id}"), new UpdateAccountRequest(account.Name, account.ParentId, true, null, type));
    }

    [Fact]
    public async Task Profitability_breaks_costs_by_type_and_contract_wip_measures_cost_to_cost()
    {
        var b = await TemplateBooks.Create(factory);
        await SetCostType(b, "5200", CostType.Labour);
        await SetCostType(b, "5100", CostType.Materials);
        var revenue = b.Accounts["4200"];
        Assert.Equal("validation", await b.Maker.Fails(HttpMethod.Put, b.Url($"/accounts/{revenue.Id}"),
            new UpdateAccountRequest(revenue.Name, revenue.ParentId, true, null, CostType.Labour), HttpStatusCode.BadRequest));

        var customer = await b.Customer("C1");
        var contract = await b.Maker.Post<DimensionResponse>(b.Url("/dimensions"), new DimensionRequest(DimensionType.Project, "CON1", "Borehole"), HttpStatusCode.Created);
        Assert.Equal("validation", await b.Maker.Fails(HttpMethod.Put, b.Url($"/dimensions/{contract.Id}/project"),
            new ProjectDetailsRequest(null, null, null, 100_000m, ProjectStatus.Active, ProjectKind.Contract, 80_000m), HttpStatusCode.BadRequest));
        await b.Maker.Put(b.Url($"/dimensions/{contract.Id}/project"),
            new ProjectDetailsRequest(customer.Id, null, null, 100_000m, ProjectStatus.Active, ProjectKind.Contract, 80_000m));
        var workOrder = await b.Maker.Post<DimensionResponse>(b.Url("/dimensions"), new DimensionRequest(DimensionType.Project, "WO1", "Pump repair"), HttpStatusCode.Created);
        await b.Maker.Put(b.Url($"/dimensions/{workOrder.Id}/project"), new ProjectDetailsRequest(null, null, null, null, ProjectStatus.Active, ProjectKind.WorkOrder));

        await b.Invoice(customer, Jan15, new TradeLineRequest(b.Account("4200"), "Stage 1", 1, 30_000m, ProjectId: contract.Id));
        await b.Post("labour", Jan15, Dr(b.Account("5200"), 20_000m, contract.Id), Cr(b.Account("1110"), 20_000m));
        await b.Post("materials", Jan15, Dr(b.Account("5100"), 20_000m, contract.Id), Cr(b.Account("1110"), 20_000m));
        await b.Post("transport", Jan15, Dr(b.Account("6700"), 1_000m, workOrder.Id), Cr(b.Account("1110"), 1_000m));
        await b.Post("rent", Jan15, Dr(b.Account("6200"), 5_000m), Cr(b.Account("1110"), 5_000m));

        var byContract = await b.Maker.Get<Profitability>(b.Url("/reports/profitability?by=Contract&from=2026-01-01&to=2026-01-31"));
        var con = byContract.Rows.Single();
        Assert.Equal((30_000m, 20_000m, 20_000m, -10_000m), (con.Revenue, con.Costs.Labour, con.Costs.Materials, con.GrossMargin));

        var byWorkOrder = await b.Maker.Get<Profitability>(b.Url("/reports/profitability?by=WorkOrder&from=2026-01-01&to=2026-01-31"));
        Assert.Equal(1_000m, byWorkOrder.Rows.Single().Costs.Unclassified);

        var byCustomer = await b.Maker.Get<Profitability>(b.Url("/reports/profitability?by=Customer&from=2026-01-01&to=2026-01-31"));
        var c1 = byCustomer.Rows.Single(r => r.Id == customer.Id);
        Assert.Equal((30_000m, 40_000m), (c1.Revenue, c1.Costs.Total));
        Assert.Equal(6_000m, byCustomer.Rows.Single(r => r.Id == null).Costs.Total);
        Assert.Equal((30_000m, 46_000m), (byCustomer.Total.Revenue, byCustomer.Total.Costs.Total));

        // Half the estimated cost is spent, so half the contract is earned: 50,000 against 30,000 invoiced.
        var wip = await b.Maker.Get<ContractWip>(b.Url("/reports/contract-wip?asOf=2026-01-31"));
        var row = wip.Contracts.Single();
        Assert.Equal((50m, 50_000m, 30_000m, 20_000m, 0m), (row.PercentComplete!.Value, row.RevenueEarned, row.RevenueInLedger, row.ContractAsset, row.ContractLiability));

        var journal = await b.Maker.Post<JournalResponse>(b.Url("/reports/contract-wip/journal"),
            new ContractWipJournalRequest(new DateOnly(2026, 1, 31), b.Account("1400"), b.Account("2400"), b.Account("4200")), HttpStatusCode.Created);
        Assert.Equal((Domain.Journals.JournalStatus.Draft, 20_000m, new DateOnly(2026, 2, 1)), (journal.Status, journal.TotalBaseDebit, journal.AutoReverseOn!.Value));
        Assert.All(journal.Lines, l => Assert.Equal(contract.Id, l.ProjectId));

        // A revised estimate above the contract value makes it onerous: the rest of the loss needs a provision.
        await b.Maker.Put(b.Url($"/dimensions/{contract.Id}/project"),
            new ProjectDetailsRequest(customer.Id, null, null, 100_000m, ProjectStatus.Active, ProjectKind.Contract, 120_000m));
        var onerous = (await b.Maker.Get<ContractWip>(b.Url("/reports/contract-wip?asOf=2026-01-31"))).Contracts.Single();
        Assert.Equal(20_000m, onerous.ExpectedLoss);
        Assert.Equal(13_334m, onerous.LossProvision);
        Assert.Equal("validation", await b.Maker.Fails(HttpMethod.Post, b.Url("/reports/contract-wip/journal"),
            new ContractWipJournalRequest(new DateOnly(2026, 1, 31), b.Account("1400"), b.Account("2400"), b.Account("4200")), HttpStatusCode.BadRequest));
    }

    [Fact]
    public async Task Cost_centre_performance_compares_spend_with_the_approved_budget()
    {
        var b = await TemplateBooks.Create(factory);
        var centre = await b.Maker.Post<DimensionResponse>(b.Url("/dimensions"), new DimensionRequest(DimensionType.CostCentre, "ADM", "Admin"), HttpStatusCode.Created);
        var budget = await b.Maker.Post<BudgetResponse>(b.Url("/budgets"), new BudgetRequest(b.Year.Id, BudgetKind.Budget, "FY", null,
            [new BudgetLineRequest(b.Account("6200"), Enumerable.Repeat(1_000m, 12).ToList(), CostCentreId: centre.Id)]), HttpStatusCode.Created);
        await b.Maker.Post<BudgetResponse>(b.Url($"/budgets/{budget.Id}/submit"), null);
        await b.Checker.Post<BudgetResponse>(b.Url($"/budgets/{budget.Id}/approve"), null);
        await b.Post("rent", Jan15, Dr(b.Account("6200"), 1_500m, costCentre: centre.Id), Cr(b.Account("1110"), 1_500m));

        var report = await b.Maker.Get<CostCentrePerformance>(b.Url("/reports/cost-centre-performance?from=2026-01-01&to=2026-01-31"));
        Assert.Equal(budget.Id, report.BudgetId);
        var adm = report.Rows.Single(r => r.CostCentreId == centre.Id);
        Assert.Equal((1_000m, 1_500m, 500m, 150m, true), (adm.Budget, adm.Expenses, adm.Variance, adm.UsedPercent!.Value, adm.OverBudget));
        Assert.Equal(500m, adm.Overspends.Single().Variance);
    }

    [Fact]
    public async Task Tax_accounts_reconcile_to_the_return_and_the_itax_files_carry_the_schedules()
    {
        var b = await TemplateBooks.Create(factory);
        var customer = await b.Maker.Post<PartyResponse>(b.Url("/customers"), new CreatePartyRequest("C1", "Registered Ltd", TaxPin: "P051234567X"), HttpStatusCode.Created);
        var walkIn = await b.Customer("C2");
        var supplier = await b.Maker.Post<PartyResponse>(b.Url("/suppliers"), new CreatePartyRequest("S1", "Supplier Ltd", TaxPin: "P059876543Y"), HttpStatusCode.Created);
        var invoice = await b.Invoice(customer, Jan15, Line(b.Account("4200"), 1, 10_000m, b.Tax("VAT16")));
        await b.Invoice(walkIn, Jan15, Line(b.Account("4100"), 1, 1_000m, b.Tax("VAT16")));
        await b.Bill(supplier, Jan15, "SUP-1", Line(b.Account("6400"), 1, 5_000m, b.Tax("VAT16")));
        // VAT paid to KRA is not from a document, so it is listed for review.
        await b.Post("kra", new DateOnly(2026, 1, 20), Dr(b.Account("2200"), 500m), Cr(b.Account("1110"), 500m));

        var rec = await b.Maker.Get<TaxReconciliation>(b.Url("/tax/reconciliation?from=2026-01-01&to=2026-01-31"));
        Assert.True(rec.Reconciled);
        var output = rec.Accounts.Single(a => a.Code == "2200");
        Assert.Equal((1_760m, 1_760m, 0m, 1_260m), (output.FromDocuments, output.Declared, output.Difference, output.ClosingBalance));
        Assert.Equal(-500m, output.OtherPostings.Single().Amount);
        var input = rec.Accounts.Single(a => a.Code == "1230");
        Assert.Equal((-800m, -800m), (input.FromDocuments, input.Declared));

        var response = await b.Maker.GetAsync(b.Url("/tax/vat-return/itax?from=2026-01-01&to=2026-01-31"));
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        using var zip = new ZipArchive(await response.Content.ReadAsStreamAsync());
        string Read(string name)
        {
            using var reader = new StreamReader(zip.GetEntry(name)!.Open());
            return reader.ReadToEnd();
        }
        var registered = Read("B_sales_registered.csv").Split('\n', StringSplitOptions.RemoveEmptyEntries);
        Assert.Equal(2, registered.Length);
        Assert.Contains($"P051234567X,Registered Ltd,,15/01/2026,{invoice.Number},Invoice,10000.00,1600.00", registered[1]);
        Assert.Equal(2, Read("C_sales_unregistered.csv").Split('\n', StringSplitOptions.RemoveEmptyEntries).Length);
        Assert.Contains("Local,P059876543Y,Supplier Ltd,,15/01/2026,SUP-1,Bill,,5000.00,800.00", Read("F_purchases.csv"));
        Assert.Contains("Net VAT payable,,,,960.00", Read("summary.csv"));
    }

    [Fact]
    public async Task Missed_mpesa_callbacks_are_found_on_the_statement_and_recovered()
    {
        var b = await TemplateBooks.Create(factory);
        var mpesa = await b.Maker.Post<BankAccountResponse>(b.Url("/bank-accounts"),
            new CreateBankAccountRequest("PAYBILL", "Paybill", BankAccountKind.MobileMoney, b.Account("1130")), HttpStatusCode.Created);
        await b.Maker.Post<MpesaEndpointResponse>(b.Url("/mpesa/endpoints"), new RegisterMpesaRequest(mpesa.Id, Random.Shared.Next(100000, 999999).ToString()),
            HttpStatusCode.Created);
        var customer = await b.Customer("C1");
        var invoice = await b.Invoice(customer, Jan15, Line(b.Account("4200"), 1, 1_000m, b.Tax("VAT16")));

        using (var content = new MultipartFormDataContent())
        {
            var file = new ByteArrayContent(Encoding.UTF8.GetBytes($"""
                Receipt No.,Completion Time,Details,Transaction Status,Paid In,Withdrawn,Balance
                SAFMISSED1,2026-01-16 09:00:00,Pay Bill from 254712***678 - JOHN DOE Acc. {invoice.Number},Completed,1160.00,,1160.00
                """));
            file.Headers.ContentType = new MediaTypeHeaderValue("text/csv");
            content.Add(file, "file", "mpesa.csv");
            using var imported = await b.Maker.PostAsync(b.Url($"/bank-accounts/{mpesa.Id}/statements"), content);
            Assert.Equal(HttpStatusCode.Created, imported.StatusCode);
        }

        var report = await b.Maker.Get<MissedCallbackReport>(b.Url($"/mpesa/missed-callbacks?bankAccountId={mpesa.Id}"));
        var missed = report.Missed.Single();
        Assert.Equal((1_160m, invoice.Number, false), (missed.Amount, missed.AccountReference, missed.MatchedInBank));

        var recovered = await b.Maker.Post<MpesaTransactionResponse>(b.Url($"/mpesa/missed-callbacks/{missed.StatementLineId}/recover"), new RecoverMpesaRequest());
        Assert.Equal((MpesaStatus.Receipted, customer.Id), (recovered.Status, recovered.CustomerId));
        Assert.Equal(0m, (await b.Maker.Get<TradeDocumentResponse>(b.Url($"/sales-invoices/{invoice.Id}"))).Outstanding);
        Assert.Empty((await b.Maker.Get<MissedCallbackReport>(b.Url($"/mpesa/missed-callbacks?bankAccountId={mpesa.Id}"))).Missed);
        Assert.Equal("already_received", await b.Maker.Fails(HttpMethod.Post, b.Url($"/mpesa/missed-callbacks/{missed.StatementLineId}/recover"),
            new RecoverMpesaRequest(), HttpStatusCode.Conflict));
    }

    [Fact]
    public async Task Supplier_statement_matches_by_reference_then_amount_and_explains_the_difference()
    {
        var b = await TemplateBooks.Create(factory);
        var supplier = await b.Supplier("S1");
        await b.Bill(supplier, new DateOnly(2026, 1, 5), "SI-100", Line(b.Account("6400"), 1, 10_000m));
        await b.Bill(supplier, new DateOnly(2026, 1, 12), "SI-101", Line(b.Account("6400"), 1, 5_000m));
        var draft = await b.Maker.Post<SettlementResponse>(b.Url("/payments"), new SettlementRequest(supplier.Id, new DateOnly(2026, 1, 20),
            b.Account("1110"), PaymentMethod.BankTransfer, 10_000m, Reference: "EFT77"), HttpStatusCode.Created);
        await b.Maker.Post<SettlementResponse>(b.Url($"/payments/{draft.Id}/submit"), null);
        await b.Checker.Post<SettlementResponse>(b.Url($"/payments/{draft.Id}/post"), null);

        var rec = await b.Maker.Post<SupplierStatementReconciliation>(b.Url($"/suppliers/{supplier.Id}/statement-reconciliation"),
            new SupplierStatementRequest(new DateOnly(2026, 1, 31), 8_200m,
            [
                new SupplierStatementLineRequest(new DateOnly(2026, 1, 5), "SI 100", 10_000m),
                new SupplierStatementLineRequest(new DateOnly(2026, 1, 12), "si-101", 5_200m),
                new SupplierStatementLineRequest(new DateOnly(2026, 1, 21), "Payment received", -10_000m),
                new SupplierStatementLineRequest(new DateOnly(2026, 1, 28), "SI-102", 3_000m),
            ]));
        Assert.Equal((8_200m, 5_000m, 3_200m, 0m), (rec.StatementBalance, rec.BooksBalance, rec.Difference, rec.Unexplained));
        Assert.Equal(["Reference", "Reference", "Amount and date"], rec.Matched.Select(m => m.MatchedBy));
        Assert.Equal(200m, rec.Matched.Single(m => m.Difference != 0).Difference);
        Assert.Equal("SI-102", rec.OnStatementOnly.Single().Line.Reference);
        Assert.Empty(rec.InBooksOnly);
    }
}
