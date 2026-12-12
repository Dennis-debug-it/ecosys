using System.Net;
using System.Text.Json;
using Ecosys.Finance.Api.Auth;
using Ecosys.Finance.Api.Contracts;
using Ecosys.Finance.Api.Controllers;
using Ecosys.Finance.Domain.Assets;
using Ecosys.Finance.Domain.Banking;
using Ecosys.Finance.Domain.Commitments;
using Ecosys.Finance.Domain.Dimensions;
using Ecosys.Finance.Domain.Integration;
using Ecosys.Finance.Domain.Trade;
using Ecosys.Finance.Infrastructure.Reporting;
using Ecosys.Finance.Infrastructure.Services;
using Ecosys.Finance.Infrastructure.Services.Assets;
using Ecosys.Finance.Infrastructure.Services.Banking;
using Ecosys.Finance.Infrastructure.Services.Planning;
using Ecosys.Finance.Infrastructure.Services.Trade;

namespace Ecosys.Finance.IntegrationTests;

/// <summary>Quotations, purchase orders and payments, billing, job costs, maintenance and project budgets from the other Ecosys modules.</summary>
public sealed class OperationsAdapterTests(FinanceApiFactory factory) : IClassFixture<FinanceApiFactory>
{
    private static async Task<IntegrationEventResponse> Send(HttpClient system, TemplateBooks b, string source, string type, string id, object payload) =>
        await system.Post<IntegrationEventResponse>(b.Url("/integration/events"), new { source, eventId = id, eventType = type, payload }, HttpStatusCode.Accepted);

    private static async Task<IntegrationEventResponse> Applied(HttpClient system, TemplateBooks b, string source, string type, string id, object payload)
    {
        var e = await Send(system, b, source, type, id, payload);
        Assert.True(e.Status is IntegrationEventStatus.Applied or IntegrationEventStatus.Posted, $"{type}: {e.ErrorCode} {e.LastError}");
        return e;
    }

    private static async Task<CommitmentRow> Commitment(TemplateBooks b, CommitmentKind kind, string number, string asOf = "2026-12-31") =>
        (await b.Maker.Get<CommitmentSummary>(b.Url($"/commitments?kind={kind}&asOf={asOf}"))).Commitments.Single(c => c.Number == number);

    private static async Task<ProjectProfitabilityRow> Project(TemplateBooks b, string code, string to = "2026-03-31") =>
        (await b.Maker.Get<ProjectProfitability>(b.Url($"/reports/project-profitability?to={to}"))).Projects.Single(p => p.Code == code);

    [Fact]
    public async Task Accepted_quotations_make_the_order_book_and_milestone_billing_uses_them_up()
    {
        var b = await TemplateBooks.Create(factory);
        var system = factory.ClientFor(b.TenantId, "ecosys-services", Permissions.PostingsSystem);
        await Applied(system, b, "crm", "customer.upserted", "c-1", new { id = "CRM-1", code = "KPA", name = "Port Authority" });
        await Applied(system, b, "projects", "project.upserted", "p-1", new { code = "BERTH-7", name = "Berth 7 cabling", kind = "Contract", customerId = "CRM-1",
            contractValue = 600_000m, status = "Active" });

        object Quote(decimal amount) => new { number = "Q-100", partyId = "CRM-1", date = "2026-03-01", description = "Berth 7 cabling",
            lines = new object[] { new { description = "Cabling works", quantity = 1m, unitPrice = amount, projectCode = "BERTH-7" } } };
        var quoted = await Applied(system, b, "crm", "quotation.approved", "q-1", Quote(500_000m));
        Assert.Equal("SalesOrder", quoted.TargetType);
        // A revised quotation replaces the lines and keeps its identity; nothing is posted.
        var revised = await Applied(system, b, "crm", "quotation.approved", "q-2", Quote(600_000m));
        Assert.Equal(quoted.TargetId, revised.TargetId);
        var order = await Commitment(b, CommitmentKind.SalesOrder, "Q-100");
        Assert.Equal((2, 600_000m, 0m, 600_000m, "KPA"), (order.Revision, order.Total, order.Used, order.Open, order.PartyCode));
        Assert.Equal(0m, await b.Net("1200"));

        // Milestone billing names the project and the quotation; lines with no account go to services revenue, tagged to the project.
        var billed = await Applied(system, b, "projects", "milestone.billed", "m-1", new { projectCode = "BERTH-7", customerId = "CRM-1", date = "2026-03-15",
            quotationNumber = "Q-100", reference = "MS-1", lines = new object[] { new { description = "Milestone 1: trenching", quantity = 1m, unitPrice = 200_000m, taxCode = "VAT16" } } });
        Assert.Equal("SalesInvoice", billed.TargetType);
        var invoice = await b.Maker.Get<TradeDocumentResponse>(b.Url($"/sales-invoices/{billed.TargetId}"));
        Assert.Equal((DocumentStatus.Draft, 232_000m), (invoice.Status, invoice.Total));
        Assert.Equal(b.Account("4200"), invoice.Lines.Single().AccountId);
        Assert.NotNull(invoice.Lines.Single().ProjectId);

        order = await Commitment(b, CommitmentKind.SalesOrder, "Q-100");
        Assert.Equal((200_000m, 400_000m), (order.Used, order.Open));
        Assert.Equal(400_000m, (await Project(b, "BERTH-7")).Backlog);
        // Before the quotation's date it was not yet in the order book.
        Assert.Empty((await b.Maker.Get<CommitmentSummary>(b.Url("/commitments?asOf=2026-02-28"))).Commitments);

        // Voiding the posted invoice gives the amount back to the order book; deleting a draft removes its use.
        await b.Maker.Post<TradeDocumentResponse>(b.Url($"/sales-invoices/{billed.TargetId}/post"), null);
        await b.Maker.Post<TradeDocumentResponse>(b.Url($"/sales-invoices/{billed.TargetId}/void"), new VoidRequest("Billed to the wrong milestone"));
        var detail = await b.Maker.Get<CommitmentDetail>(b.Url($"/commitments/{order.Id}"));
        Assert.Equal((0m, 600_000m), (detail.Commitment.Used, detail.Commitment.Open));
        Assert.False(detail.Uses.Single().Counts);
        var second = await Applied(system, b, "projects", "milestone.billed", "m-2", new { projectCode = "BERTH-7", customerId = "CRM-1", date = "2026-03-16",
            quotationNumber = "Q-100", lines = new object[] { new { description = "Milestone 1, rebilled", quantity = 1m, unitPrice = 150_000m } } });
        Assert.Equal(150_000m, (await Commitment(b, CommitmentKind.SalesOrder, "Q-100")).Used);
        using (var deleted = await b.Maker.DeleteAsync(b.Url($"/sales-invoices/{second.TargetId}")))
            Assert.Equal(HttpStatusCode.NoContent, deleted.StatusCode);
        Assert.Single((await b.Maker.Get<CommitmentDetail>(b.Url($"/commitments/{order.Id}"))).Uses);

        // A cancelled quotation leaves the order book, cannot be revised and cannot be billed against.
        await Applied(system, b, "crm", "quotation.cancelled", "q-3", new { number = "Q-100", reason = "Customer withdrew" });
        order = await Commitment(b, CommitmentKind.SalesOrder, "Q-100");
        Assert.Equal((CommitmentStatus.Cancelled, 0m, "Customer withdrew"), (order.Status, order.Open, order.StatusReason));
        Assert.Equal("commitment_closed", (await Send(system, b, "crm", "quotation.approved", "q-4", Quote(1m))).ErrorCode);
        var late = await Send(system, b, "serviceops", "workorder.billed", "w-1", new { projectCode = "BERTH-7", customerCode = "KPA", date = "2026-03-20",
            quotationNumber = "Q-100", lines = new object[] { new { description = "Call-out", quantity = 1m, unitPrice = 5_000m } } });
        Assert.Equal("commitment_closed", late.ErrorCode);
        Assert.Equal("invalid_payload", (await Send(system, b, "serviceops", "contract.billed", "w-2", new { projectCode = "BERTH-7", date = "2026-03-20",
            lines = new object[] { new { description = "Retainer", quantity = 1m, unitPrice = 5_000m } } })).ErrorCode);
    }

    [Fact]
    public async Task Purchase_orders_give_committed_cost_until_received_or_billed_and_payments_arrive_as_drafts()
    {
        var b = await TemplateBooks.Create(factory);
        var system = factory.ClientFor(b.TenantId, "ecosys-services", Permissions.PostingsSystem);
        await Applied(system, b, "procurement", "supplier.upserted", "s-1", new { id = "SUP-42", name = "Mombasa Cement Co" });
        await Applied(system, b, "projects", "project.upserted", "p-1", new { code = "SITE-1", name = "Site 1", estimatedTotalCost = 100_000m });
        await b.Maker.Post<BankAccountResponse>(b.Url("/bank-accounts"),
            new CreateBankAccountRequest("KCB", "KCB Current", BankAccountKind.Bank, b.Account("1110"), "KCB", "1100223344"), HttpStatusCode.Created);

        await Applied(system, b, "procurement", "po.approved", "po-1", new { number = "PO-1", partyId = "SUP-42", date = "2026-03-01", lines = new object[]
        {
            new { description = "Cement 50 bags", quantity = 50m, unitPrice = 800m, accountCode = "1300", projectCode = "SITE-1" },
            new { description = "Delivery", quantity = 1m, unitPrice = 2_000m, accountCode = "6700", projectCode = "SITE-1" },
        } });
        var site = await Project(b, "SITE-1");
        Assert.Equal((42_000m, 0m, 100_000m, 42.0m), (site.Committed, site.Costs, site.BudgetedCosts!.Value, site.CostToBudgetWithCommittedPercent!.Value));

        // The goods received note uses the cement; the bill uses only its own lines that did not come through a note.
        await Applied(system, b, "procurement", "grn.received", "g-1", new { grnNumber = "GRN-1", supplierId = "SUP-42", date = "2026-03-05", poNumber = "PO-1",
            lines = new object[] { new { description = "Cement 50 bags", quantity = 50m, unitPrice = 800m, accountCode = "1300", projectCode = "SITE-1" } } });
        Assert.Equal((40_000m, 2_000m), await Used(b, "PO-1"));
        Assert.Equal(2_000m, (await Project(b, "SITE-1")).Committed);

        var billed = await Applied(system, b, "procurement", "bill.received", "b-1", new { partyId = "SUP-42", date = "2026-03-10", reference = "INV-78", poNumber = "PO-1",
            lines = new object[]
            {
                new { description = "Cement 50 bags", quantity = 50m, unitPrice = 800m, grnNumber = "GRN-1", taxCode = "VAT16" },
                new { description = "Delivery", quantity = 1m, unitPrice = 2_000m, accountCode = "6700", taxCode = "VAT16", projectCode = "SITE-1" },
            } });
        Assert.Equal((42_000m, 0m), await Used(b, "PO-1"));
        Assert.Equal(0m, (await Project(b, "SITE-1")).Committed);

        // Payment for a bill still awaiting approval waits in the inbox; once it is posted, the payment becomes a draft.
        object Payment = new { paymentId = "PAY-9", supplierId = "SUP-42", date = "2026-03-20", bankAccountCode = "KCB",
            bills = new object[] { new { reference = "INV-78", amount = 48_720m } } };
        Assert.Equal("bill_not_posted", (await Send(system, b, "procurement", "payment.made", "pay-1", Payment)).ErrorCode);
        Assert.Equal("mapping_missing", (await Send(system, b, "procurement", "payment.made", "pay-0", new { paymentId = "PAY-8", supplierId = "SUP-42",
            date = "2026-03-20", bankAccountCode = "KCB", bills = new object[] { new { reference = "NOPE", amount = 1m } } })).ErrorCode);
        await b.Maker.Post<TradeDocumentResponse>(b.Url($"/bills/{billed.TargetId}/submit"), null);
        await b.Checker.Post<TradeDocumentResponse>(b.Url($"/bills/{billed.TargetId}/post"), null);
        var paid = await Applied(system, b, "procurement", "payment.made", "pay-2", Payment);
        Assert.Equal("SupplierPayment", paid.TargetType);
        var payment = await b.Maker.Get<SettlementResponse>(b.Url($"/payments/{paid.TargetId}"));
        Assert.Equal((DocumentStatus.Draft, "PAY-9"), (payment.Status, payment.Reference));
        Assert.Equal(48_720m, payment.Allocations.Single().Amount);

        // A closed order releases what was never received.
        await Applied(system, b, "procurement", "po.approved", "po-2", new { number = "PO-2", partyId = "SUP-42", date = "2026-03-02",
            lines = new object[] { new { description = "Steel", quantity = 1m, unitPrice = 30_000m, accountCode = "1300", projectCode = "SITE-1" } } });
        Assert.Equal(30_000m, (await Project(b, "SITE-1")).Committed);
        await Applied(system, b, "procurement", "po.closed", "po-3", new { number = "PO-2", reason = "Short-closed" });
        Assert.Equal(0m, (await Project(b, "SITE-1")).Committed);
        Assert.Equal("commitment_closed", (await Send(system, b, "procurement", "po.closed", "po-4", new { number = "PO-2" })).ErrorCode);
        var open = await b.Maker.Get<CommitmentSummary>(b.Url("/commitments?openOnly=true&asOf=2026-12-31"));
        Assert.Equal((0, 0m), (open.Commitments.Count, open.OpenPurchaseOrders));
    }

    private static async Task<(decimal Used, decimal Open)> Used(TemplateBooks b, string number)
    {
        var row = await Commitment(b, CommitmentKind.PurchaseOrder, number);
        return (row.Used, row.Open);
    }

    [Fact]
    public async Task Job_costs_post_to_the_project_and_maintenance_is_linked_to_the_asset()
    {
        var b = await TemplateBooks.Create(factory);
        var system = factory.ClientFor(b.TenantId, "ecosys-services", Permissions.PostingsSystem);
        var ops = await b.Maker.Post<DimensionResponse>(b.Url("/dimensions"), new DimensionRequest(DimensionType.CostCentre, "OPS", "Operations"), HttpStatusCode.Created);
        var project = await Applied(system, b, "projects", "project.upserted", "p-1", new { code = "WO-9", name = "Pump refit", kind = "WorkOrder" });

        // The approved budget from Projects sets the project's cost budget and contract value.
        await Applied(system, b, "projects", "budget.approved", "pb-1", new { code = "WO-9", estimatedTotalCost = 50_000m, contractValue = 80_000m });
        var details = await b.Maker.Get<DimensionResponse>(b.Url($"/dimensions/{project.TargetId}"));
        Assert.Equal((50_000m, 80_000m, ProjectKind.WorkOrder), (details.EstimatedTotalCost, details.ContractValue, details.ProjectKind));

        var costs = await Applied(system, b, "serviceops", "costs.incurred", "k-1", new { reference = "WO-9/1", date = "2026-03-20", projectCode = "WO-9",
            lines = new object[]
            {
                new { type = "Labour", amount = 10_000m, description = "Technicians, 2 days", costCentreCode = "OPS" },
                new { type = "Materials", amount = 5_000m, description = "Seals and bearings" },
                new { type = "Transport", amount = 1_500m, description = "Site travel" },
            } });
        Assert.Equal("JobCosts", costs.TargetType);
        Assert.Equal((10_000m, -10_000m, 5_000m, -5_000m, 1_500m, -1_500m),
            (await b.Net("5200"), await b.Net("6100"), await b.Net("5100"), await b.Net("1300"), await b.Net("6700"), await b.Net("2300")));
        // Only the cost side carries the project, so moving labour in from salaries is counted once.
        var row = await Project(b, "WO-9");
        Assert.Equal((16_500m, 50_000m, 33.0m), (row.Costs, row.BudgetedCosts!.Value, row.CostToBudgetPercent!.Value));
        var journal = await b.Maker.Get<JournalResponse>(b.Url($"/journals/{costs.JournalEntryId}"));
        Assert.Equal("SERVICEOPS", journal.SourceSystem);
        Assert.All(journal.Lines.Where(l => l.Debit > 0), l => Assert.Equal(project.TargetId, l.ProjectId));
        Assert.All(journal.Lines.Where(l => l.Credit > 0), l => Assert.Null(l.ProjectId));
        Assert.Equal("invalid_payload", (await Send(system, b, "serviceops", "costs.incurred", "k-2", new { reference = "WO-9/2", date = "2026-03-20",
            lines = new object[] { new { type = "Other", amount = 100m, description = "Sundry" } } })).ErrorCode);

        // Maintenance from CMMS lands on the asset's cost centre and builds its cost of ownership.
        var category = await b.Maker.Post<AssetCategoryResponse>(b.Url("/asset-categories"), new AssetCategoryRequest("PLANT", new AssetCategorySettings(
            "Plant", b.Account("1520"), b.Account("1590"), b.Account("6600"), b.Account("4910"), b.Account("6610"), b.Account("3300"),
            DepreciationMethod.StraightLine, 60, 0m, 0m, 12.5m, DepreciationMethod.StraightLine)), HttpStatusCode.Created);
        var asset = await b.Maker.Post<JsonElement>(b.Url("/fixed-assets"), new { categoryId = category.Id, name = "Generator 100kVA", acquisitionDate = "2026-01-10",
            inServiceDate = "2026-01-10", cost = 1_200_000m, tagNumber = "GEN-01", costCentreId = ops.Id }, HttpStatusCode.Created);
        var assetId = asset.GetProperty("id").GetGuid();

        Assert.Equal("invalid_payload", (await Send(system, b, "cmms", "maintenance.completed", "mt-0", new { reference = "MWO-1", date = "2026-03-25",
            lines = new object[] { new { type = "Maintenance", amount = 7_000m, description = "Service" } } })).ErrorCode);
        Assert.Equal("mapping_missing", (await Send(system, b, "cmms", "maintenance.completed", "mt-9", new { reference = "MWO-1", date = "2026-03-25", assetTag = "NOPE",
            lines = new object[] { new { type = "Maintenance", amount = 7_000m, description = "Service" } } })).ErrorCode);
        var maintained = await Applied(system, b, "cmms", "maintenance.completed", "mt-1", new { reference = "MWO-1", date = "2026-03-25", assetTag = "GEN-01",
            lines = new object[]
            {
                new { type = "Other", amount = 7_000m, description = "500-hour service" },
                new { type = "Materials", amount = 3_000m, description = "Filters" },
            } });
        Assert.Equal((7_000m, -8_000m), (await b.Net("6800"), await b.Net("1300")));
        var maintenanceJournal = await b.Maker.Get<JournalResponse>(b.Url($"/journals/{maintained.JournalEntryId}"));
        Assert.All(maintenanceJournal.Lines, l => Assert.Equal(ops.Id, l.CostCentreId));

        var report = await b.Maker.Get<AssetMaintenanceReport>(b.Url("/reports/fixed-assets/maintenance?from=2026-01-01&to=2026-12-31"));
        var generator = report.Assets.Single();
        Assert.Equal((assetId, 10_000m, 1), (generator.AssetId, generator.Maintenance, generator.Jobs));
        Assert.Equal(new DateOnly(2026, 3, 25), generator.LastMaintained);

        // A reversed maintenance journal no longer counts.
        await b.Checker.Post<JournalResponse>(b.Url($"/journals/{maintained.JournalEntryId}/reverse"), new ReverseJournalRequest(new DateOnly(2026, 3, 26), "Wrong asset"),
            HttpStatusCode.Created);
        Assert.Empty((await b.Maker.Get<AssetMaintenanceReport>(b.Url("/reports/fixed-assets/maintenance?from=2026-01-01&to=2026-12-31"))).Assets);
    }
}
