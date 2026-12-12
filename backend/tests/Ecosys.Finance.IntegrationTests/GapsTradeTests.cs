using System.Net;
using Ecosys.Finance.Api.Contracts;
using Ecosys.Finance.Infrastructure.Services.Trade;
using static Ecosys.Finance.IntegrationTests.TradeBooks;

namespace Ecosys.Finance.IntegrationTests;

public sealed class GapsTradeTests(FinanceApiFactory factory) : IClassFixture<FinanceApiFactory>
{
    [Fact]
    public async Task Sales_debit_note_adds_to_its_invoice_and_is_settled_like_one()
    {
        var b = await TemplateBooks.Create(factory);
        var customer = await b.Customer("D001");
        var invoice = await b.Invoice(customer, Jan10, Line(b.Account("4200"), 1, 10_000m, b.Tax("VAT16")));

        Assert.Equal("validation", await b.Maker.Fails(HttpMethod.Post, b.Url("/sales-debit-notes"),
            new TradeDocumentRequest(customer.Id, Jan10, [Line(b.Account("4200"), 1, 500m)]), HttpStatusCode.BadRequest));

        var debit = await b.Maker.Post<TradeDocumentResponse>(b.Url("/sales-debit-notes"),
            new TradeDocumentRequest(customer.Id, new DateOnly(2026, 1, 15), [Line(b.Account("4200"), 1, 1_000m, b.Tax("VAT16"))],
                OriginalDocumentId: invoice.Id), HttpStatusCode.Created);
        debit = await b.Maker.Post<TradeDocumentResponse>(b.Url($"/sales-debit-notes/{debit.Id}/post"), null);
        Assert.Equal(("SDN-FY2026-000001", 1_160m, 1_160m), (debit.Number, debit.Total, debit.Outstanding));
        Assert.Equal(new DateOnly(2026, 2, 14), debit.DueDate);
        Assert.Equal(12_760m, await b.Net("1200"));
        Assert.Equal(-1_760m, await b.Net("2200"));

        // One receipt settles both the invoice and the debit note.
        await b.Receipt(customer, new DateOnly(2026, 2, 1), b.Account("1110"), null, (invoice.Id, 11_600m), (debit.Id, 1_160m));
        Assert.Equal(0m, (await b.Maker.Get<TradeDocumentResponse>(b.Url($"/sales-debit-notes/{debit.Id}"))).Outstanding);
        Assert.Equal(0m, await b.Net("1200"));
        await b.AssertReconciled("receivables");
    }

    [Fact]
    public async Task Supplier_debit_note_increases_what_is_owed()
    {
        var b = await TemplateBooks.Create(factory);
        var supplier = await b.Supplier("S001");
        var bill = await b.Bill(supplier, Jan10, "INV-77", Line(b.Account("6100"), 1, 20_000m));
        var draft = await b.Maker.Post<TradeDocumentResponse>(b.Url("/supplier-debit-notes"),
            new TradeDocumentRequest(supplier.Id, Jan10, [Line(b.Account("6100"), 1, 2_000m)], Reference: "DN-5", OriginalDocumentId: bill.Id),
            HttpStatusCode.Created);
        await b.Maker.Post<TradeDocumentResponse>(b.Url($"/supplier-debit-notes/{draft.Id}/submit"), null);
        var posted = await b.Checker.Post<TradeDocumentResponse>(b.Url($"/supplier-debit-notes/{draft.Id}/post"), null);
        Assert.Equal("PDN-FY2026-000001", posted.Number);
        Assert.Equal(-22_000m, await b.Net("2100"));
        await b.AssertReconciled("payables");
    }

    [Fact]
    public async Task Journals_drill_down_to_their_source_records()
    {
        var b = await TemplateBooks.Create(factory);
        var customer = await b.Customer("D010");
        var invoice = await b.Invoice(customer, Jan10, Line(b.Account("4200"), 1, 1_000m));
        var source = await b.Maker.Get<System.Text.Json.JsonElement>(b.Url($"/journals/{invoice.JournalId}/source"));
        Assert.Equal("document", source.GetProperty("entityType").GetString());
        Assert.Equal($"/sales-invoices/{invoice.Id}", source.GetProperty("link").GetString());

        var receipt = await b.Receipt(customer, Jan10, b.Account("1110"), null, (invoice.Id, 1_000m));
        source = await b.Maker.Get<System.Text.Json.JsonElement>(b.Url($"/journals/{receipt.JournalId}/source"));
        Assert.Equal($"/receipts/{receipt.Id}", source.GetProperty("link").GetString());

        var manual = await b.Post("manual-1", Jan10, new Ecosys.Finance.Infrastructure.Services.JournalLineRequest(b.Account("1110"), 5m, 0m),
            new Ecosys.Finance.Infrastructure.Services.JournalLineRequest(b.Account("4200"), 0m, 5m));
        using var none = await b.Maker.GetAsync(b.Url($"/journals/{manual.Id}/source"));
        Assert.Equal(HttpStatusCode.NoContent, none.StatusCode);
    }
}

public sealed class AssetTagTests(FinanceApiFactory factory) : IClassFixture<FinanceApiFactory>
{
    [Fact]
    public async Task Assets_carry_a_unique_tag_number_and_searchable_tags()
    {
        var b = await TemplateBooks.Create(factory);
        var categories = await b.Maker.Get<List<System.Text.Json.JsonElement>>(b.Url("/asset-categories"));
        Guid category;
        if (categories.Count > 0) category = categories[0].GetProperty("id").GetGuid();
        else
        {
            var created = await b.Maker.Post<System.Text.Json.JsonElement>(b.Url("/asset-categories"), new
            {
                code = "CMP",
                isActive = true,
                settings = new
                {
                    name = "Computers", costAccountId = b.Account("1520"), accumulatedDepreciationAccountId = b.Account("1590"),
                    depreciationExpenseAccountId = b.Accounts.Values.First(a => a.Name.Contains("Depreciation", StringComparison.OrdinalIgnoreCase) && a.Type == Ecosys.Finance.Domain.Ledger.AccountType.Expense).Id,
                    disposalAccountId = b.Account("4200"), impairmentAccountId = b.Account("6100"), revaluationSurplusAccountId = (Guid?)null,
                    method = "StraightLine", usefulLifeMonths = 36, reducingRatePercent = 0, residualPercent = 0, taxRatePercent = 25, taxMethod = "StraightLine",
                },
            }, HttpStatusCode.Created);
            category = created.GetProperty("id").GetGuid();
        }

        object Asset(string name, string tag) => new
        {
            categoryId = category, name, acquisitionDate = "2026-01-10", inServiceDate = "2026-01-10", cost = 100_000m, tagNumber = tag,
            tags = new[] { "IT", "Nairobi", "it" },
        };
        var laptop = await b.Maker.Post<System.Text.Json.JsonElement>(b.Url("/fixed-assets"), Asset("Laptop", "TAG-0001"), HttpStatusCode.Created);
        Assert.Equal(["IT", "Nairobi"], laptop.GetProperty("tags").EnumerateArray().Select(t => t.GetString()));
        Assert.Equal("duplicate_tag", await b.Maker.Fails(HttpMethod.Post, b.Url("/fixed-assets"), Asset("Printer", "TAG-0001"), HttpStatusCode.Conflict));

        var found = await b.Maker.Get<System.Text.Json.JsonElement>(b.Url("/fixed-assets/by-tag/TAG-0001"));
        Assert.Equal(laptop.GetProperty("id").GetGuid(), found.GetProperty("id").GetGuid());
        Assert.Single(await b.Maker.Get<List<System.Text.Json.JsonElement>>(b.Url("/fixed-assets?tag=Nairobi")));
        await b.Maker.Put(b.Url($"/fixed-assets/{laptop.GetProperty("id").GetGuid()}/tags"), new { tagNumber = "TAG-0002", tags = new[] { "Mombasa" } });
        Assert.Empty(await b.Maker.Get<List<System.Text.Json.JsonElement>>(b.Url("/fixed-assets?tag=Nairobi")));
    }
}
