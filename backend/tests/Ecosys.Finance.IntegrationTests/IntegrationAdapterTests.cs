using System.Net;
using Ecosys.Finance.Api.Auth;
using Ecosys.Finance.Api.Contracts;
using Ecosys.Finance.Api.Controllers;
using Ecosys.Finance.Domain.Dimensions;
using Ecosys.Finance.Domain.Integration;
using Ecosys.Finance.Domain.Trade;
using Ecosys.Finance.Infrastructure.Services.Planning;

namespace Ecosys.Finance.IntegrationTests;

public sealed class IntegrationAdapterTests(FinanceApiFactory factory) : IClassFixture<FinanceApiFactory>
{
    private static object Event(string source, string type, string id, object payload) => new { source, eventId = id, eventType = type, payload };

    private static async Task<IntegrationEventResponse> Send(HttpClient system, TemplateBooks b, string source, string type, string id, object payload) =>
        await system.Post<IntegrationEventResponse>(b.Url("/integration/events"), Event(source, type, id, payload), HttpStatusCode.Accepted);

    [Fact]
    public async Task Crm_and_procurement_master_data_upsert_by_their_ids_and_documents_arrive_as_drafts()
    {
        var b = await TemplateBooks.Create(factory);
        var crm = factory.ClientFor(b.TenantId, "crm-service", Permissions.PostingsSystem);

        var created = await Send(crm, b, "crm", "customer.upserted", "c-1", new { id = "CRM-881", code = "C881", name = "Wanjiru Hardware", taxPin = "P051234567Z", creditLimit = 50_000m });
        Assert.Equal(IntegrationEventStatus.Applied, created.Status);
        Assert.Equal("Customer", created.TargetType);
        var customer = await b.Maker.Get<PartyResponse>(b.Url($"/customers/{created.TargetId}"));
        Assert.Equal(("C881", "Wanjiru Hardware", 50_000m), (customer.Code, customer.Name, customer.CreditLimit));

        // A later event updates the same customer; fields left out keep their values.
        var updated = await Send(crm, b, "crm", "customer.upserted", "c-2", new { id = "CRM-881", name = "Wanjiru Hardware Ltd", email = "accounts@wanjiru.example" });
        Assert.Equal(created.TargetId, updated.TargetId);
        customer = await b.Maker.Get<PartyResponse>(b.Url($"/customers/{created.TargetId}"));
        Assert.Equal(("Wanjiru Hardware Ltd", "accounts@wanjiru.example", "P051234567Z"), (customer.Name, customer.Email, customer.TaxPin));

        // An invoice for an unknown customer waits; one for a linked customer becomes a draft for finance to post.
        var invoice = new { partyId = "CRM-881", date = "2026-03-02", reference = "Q-77", lines = new object[]
        {
            new { description = "Installation", quantity = 2m, unitPrice = 5_000m, accountCode = "4200", taxCode = "VAT16" },
        } };
        var orphan = await Send(crm, b, "crm", "invoice.created", "i-0", new { partyId = "CRM-999", date = "2026-03-02", lines = invoice.lines });
        Assert.Equal((IntegrationEventStatus.Failed, "mapping_missing"), (orphan.Status, orphan.ErrorCode));
        var drafted = await Send(crm, b, "crm", "invoice.created", "i-1", invoice);
        Assert.Equal("SalesInvoice", drafted.TargetType);
        var draft = await b.Maker.Get<TradeDocumentResponse>(b.Url($"/sales-invoices/{drafted.TargetId}"));
        Assert.Equal((DocumentStatus.Draft, 11_600m, "Q-77"), (draft.Status, draft.Total, draft.Reference));
        Assert.Equal(0m, await b.Net("1200"));

        // An applied event cannot be set aside: the record it made is changed instead.
        Assert.Equal("event_applied", await b.Maker.Fails(HttpMethod.Post, b.Url($"/integration/events/{drafted.Id}/ignore"), new IgnoreEventRequest("x"),
            HttpStatusCode.UnprocessableEntity));
        var types = await b.Maker.Get<List<EventTypeResponse>>(b.Url("/integration/event-types"));
        Assert.Contains(types, t => t is { Source: "hrmis", EventType: "payroll.posted" });
    }

    [Fact]
    public async Task Goods_received_accrue_to_grni_and_the_bill_clears_it()
    {
        var b = await TemplateBooks.Create(factory);
        var procurement = factory.ClientFor(b.TenantId, "procurement-service", Permissions.PostingsSystem);
        var supplier = await Send(procurement, b, "procurement", "supplier.upserted", "s-1", new { id = "SUP-42", name = "Mombasa Cement Co", paymentTermsDays = 45 });
        Assert.Equal("Supplier", supplier.TargetType);

        var grn = await Send(procurement, b, "procurement", "grn.received", "g-1", new { grnNumber = "GRN-1001", supplierId = "SUP-42", date = "2026-03-05",
            lines = new object[] { new { description = "Cement 50 bags", quantity = 50m, unitPrice = 800m, accountCode = "1300" } } });
        Assert.Equal(IntegrationEventStatus.Posted, grn.Status);
        Assert.NotNull(grn.JournalEntryId);
        Assert.Equal(40_000m, await b.Net("1300"));
        Assert.Equal(-40_000m, await b.Net("2110"));

        // The same note under a new event id is refused; a bill for more than was received waits.
        var again = await Send(procurement, b, "procurement", "grn.received", "g-2", new { grnNumber = "GRN-1001", supplierId = "SUP-42", date = "2026-03-05",
            lines = new object[] { new { description = "Cement", quantity = 1m, unitPrice = 1m, accountCode = "1300" } } });
        Assert.Equal("duplicate_grn", again.ErrorCode);
        var over = await Send(procurement, b, "procurement", "bill.received", "b-0", new { partyId = "SUP-42", date = "2026-03-10", reference = "INV-77",
            lines = new object[] { new { description = "Cement", quantity = 50m, unitPrice = 900m, grnNumber = "GRN-1001" } } });
        Assert.Equal("grn_overbilled", over.ErrorCode);

        var billed = await Send(procurement, b, "procurement", "bill.received", "b-1", new { partyId = "SUP-42", date = "2026-03-10", reference = "INV-78",
            lines = new object[]
            {
                new { description = "Cement 50 bags", quantity = 50m, unitPrice = 800m, grnNumber = "GRN-1001", taxCode = "VAT16" },
                new { description = "Delivery", quantity = 1m, unitPrice = 2_000m, accountCode = "6700", taxCode = "VAT16" },
            } });
        Assert.Equal("PurchaseBill", billed.TargetType);
        await b.Maker.Post<TradeDocumentResponse>(b.Url($"/bills/{billed.TargetId}/submit"), null);
        var bill = await b.Checker.Post<TradeDocumentResponse>(b.Url($"/bills/{billed.TargetId}/post"), null);
        Assert.Equal(48_720m, bill.Total);
        Assert.Equal(0m, await b.Net("2110"));
        Assert.Equal(-48_720m, await b.Net("2100"));
    }

    [Fact]
    public async Task Projects_and_work_orders_upsert_and_payroll_posts_by_cost_centre()
    {
        var b = await TemplateBooks.Create(factory);
        var system = factory.ClientFor(b.TenantId, "ecosys-services", Permissions.PostingsSystem);
        await Send(system, b, "crm", "customer.upserted", "c-1", new { id = "CRM-1", code = "KPA", name = "Port Authority" });

        var contract = await Send(system, b, "projects", "project.upserted", "p-1", new { code = "BERTH-7", name = "Berth 7 cabling", kind = "Contract",
            customerId = "CRM-1", contractValue = 2_000_000m, estimatedTotalCost = 1_500_000m, status = "Active" });
        Assert.Equal(IntegrationEventStatus.Applied, contract.Status);
        var project = await b.Maker.Get<DimensionResponse>(b.Url($"/dimensions/{contract.TargetId}"));
        Assert.Equal((ProjectKind.Contract, 2_000_000m, 1_500_000m), (project.ProjectKind, project.ContractValue, project.EstimatedTotalCost));
        var revised = await Send(system, b, "projects", "project.upserted", "p-2", new { code = "BERTH-7", name = "Berth 7 cabling", estimatedTotalCost = 1_600_000m });
        Assert.Equal(contract.TargetId, revised.TargetId);
        Assert.Equal(1_600_000m, (await b.Maker.Get<DimensionResponse>(b.Url($"/dimensions/{contract.TargetId}"))).EstimatedTotalCost);

        var workOrder = await Send(system, b, "cmms", "workorder.upserted", "w-1", new { code = "WO-311", name = "Generator service" });
        Assert.Equal(ProjectKind.WorkOrder, (await b.Maker.Get<DimensionResponse>(b.Url($"/dimensions/{workOrder.TargetId}"))).ProjectKind);

        var ops = await b.Maker.Post<DimensionResponse>(b.Url("/dimensions"), new DimensionRequest(DimensionType.CostCentre, "OPS", "Operations"), HttpStatusCode.Created);
        var unbalanced = await Send(system, b, "hrmis", "payroll.posted", "pr-0", new { payrollId = "PR-2026-02", date = "2026-02-28",
            costs = new object[] { new { gross = 100_000m } }, paye = 20_000m, nssf = 4_320m, shif = 2_750m, housingLevy = 3_000m, netPay = 1m });
        Assert.Equal("payroll_unbalanced", unbalanced.ErrorCode);

        var payroll = await Send(system, b, "hrmis", "payroll.posted", "pr-1", new { payrollId = "PR-2026-03", date = "2026-03-31",
            costs = new object[]
            {
                new { gross = 100_000m, employerContributions = 3_660m, costCentreCode = "OPS" },
                new { gross = 50_000m, employerContributions = 2_910m, projectCode = "BERTH-7" },
            },
            paye = 30_000m, nssf = 8_640m, shif = 4_125m, housingLevy = 4_500m, nita = 100m, otherDeductions = 5_000m, netPay = 104_205m });
        Assert.Equal(IntegrationEventStatus.Posted, payroll.Status);
        Assert.Equal(150_000m, await b.Net("6100"));
        Assert.Equal(6_570m, await b.Net("6110"));
        Assert.Equal(-30_000m, await b.Net("2230"));
        Assert.Equal(-17_365m, await b.Net("2250"));
        Assert.Equal(-104_205m, await b.Net("2260"));
        var byCentre = await b.Maker.Get<Ecosys.Finance.Infrastructure.Reporting.Profitability>(b.Url("/reports/profitability?by=CostCentre&from=2026-03-01&to=2026-03-31"));
        Assert.Equal(103_660m, byCentre.Rows.Single(r => r.Id == ops.Id).Costs.Total);
    }
}
