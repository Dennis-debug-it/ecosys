using System.Net;
using System.Net.Http.Headers;
using ClosedXML.Excel;
using Ecosys.Finance.Api.Contracts;
using Ecosys.Finance.Api.Controllers;
using Ecosys.Finance.Domain.Banking;
using Ecosys.Finance.Domain.Budgets;
using Ecosys.Finance.Domain.Common;
using Ecosys.Finance.Domain.Migration;
using Ecosys.Finance.Infrastructure.Services;
using Ecosys.Finance.Infrastructure.Services.Banking;
using Ecosys.Finance.Infrastructure.Services.Planning;

namespace Ecosys.Finance.IntegrationTests;

/// <summary>Every upload that takes CSV also takes an Excel workbook (.xlsx).</summary>
public sealed class ExcelImportTests(FinanceApiFactory factory) : IClassFixture<FinanceApiFactory>
{
    /// <summary>A workbook whose first sheet holds the rows; a value starting with '=' is a formula.</summary>
    private static byte[] Workbook(params object?[][] rows)
    {
        using var workbook = new XLWorkbook();
        var sheet = workbook.Worksheets.Add("Data");
        for (var r = 0; r < rows.Length; r++)
            for (var c = 0; c < rows[r].Length; c++)
            {
                var cell = sheet.Cell(r + 1, c + 1);
                switch (rows[r][c])
                {
                    case null: break;
                    case string s when s.StartsWith('='): cell.FormulaA1 = s[1..]; break;
                    case string s: cell.Value = s; break;
                    case DateTime d: cell.Value = d; break;
                    case decimal m: cell.Value = (double)m; break;
                    case int i: cell.Value = i; break;
                    case double d: cell.Value = d; break;
                    default: throw new ArgumentException("Unsupported cell value");
                }
            }
        using var output = new MemoryStream();
        workbook.SaveAs(output);
        return output.ToArray();
    }

    private static async Task<HttpResponseMessage> Upload(HttpClient client, string url, byte[] bytes, string fileName)
    {
        using var form = new MultipartFormDataContent();
        var file = new ByteArrayContent(bytes);
        file.Headers.ContentType = new MediaTypeHeaderValue(Spreadsheet.ContentType);
        form.Add(file, "file", fileName);
        return await client.PostAsync(url, form);
    }

    private static async Task<T> Read<T>(HttpResponseMessage response, HttpStatusCode expected)
    {
        var text = await response.Content.ReadAsStringAsync();
        Assert.True(response.StatusCode == expected, text);
        return System.Text.Json.JsonSerializer.Deserialize<T>(text, Api.Json)!;
    }

    [Fact]
    public async Task Customers_import_from_a_workbook_with_errors_named_by_the_excel_row()
    {
        var b = await TemplateBooks.Create(factory);
        var bad = Workbook(
            ["code", "name", "payment_terms_days", "phone"],
            ["007", "Leading zero kept", 30, "0712345678"],
            [null, null, null, null],
            ["C2", "Bad terms", "thirty", null]);
        var invalid = await Read<ImportBatchResponse>(await Upload(b.Maker, b.Url("/imports?kind=Customers"), bad, "customers.xlsx"), HttpStatusCode.Created);
        Assert.Equal(ImportStatus.Invalid, invalid.Status);
        Assert.Contains(invalid.Errors, e => e.StartsWith("Row 4") && e.Contains("payment_terms_days"));

        var good = Workbook(
            ["code", "name", "payment_terms_days", "phone"],
            ["007", "Leading zero kept", 30, "0712345678"],
            ["C2", "Formula terms", "=15*2", null]);
        var batch = await Read<ImportBatchResponse>(await Upload(b.Maker, b.Url("/imports?kind=Customers"), good, "customers.xlsx"), HttpStatusCode.Created);
        Assert.True(batch.Status == ImportStatus.Validated, string.Join("; ", batch.Errors));
        Assert.Equal(2, batch.RowCount);
        await b.Maker.Post<ImportBatchResponse>(b.Url($"/imports/{batch.Id}/commit"), null);

        var customers = await b.Maker.Get<List<PartyResponse>>(b.Url("/customers"));
        Assert.Equal("0712345678", customers.Single(c => c.Code == "007").Phone);
        Assert.Equal(30, customers.Single(c => c.Code == "C2").PaymentTermsDays);
    }

    [Fact]
    public async Task Bank_statement_imports_from_a_workbook_with_real_dates_and_numbers()
    {
        var b = await TemplateBooks.Create(factory);
        var bank = await b.Maker.Post<BankAccountResponse>(b.Url("/bank-accounts"),
            new CreateBankAccountRequest("KCB", "KCB Current", BankAccountKind.Bank, b.Account("1110"), "KCB", "1100223344"), HttpStatusCode.Created);
        var bytes = Workbook(
            ["Date", "Description", "Money In", "Money Out", "Balance"],
            [new DateTime(2026, 1, 21), "Transfer from C100, January", 50_000m, null, 50_000m],
            [new DateTime(2026, 1, 31, 16, 45, 0), "Ledger fee", null, "=300+50", 49_650m]);

        var result = await Read<StatementImportResponse>(await Upload(b.Maker, b.Url($"/bank-accounts/{bank.Id}/statements"), bytes, "kcb.xlsx"), HttpStatusCode.Created);
        Assert.Equal(2, result.LineCount);
        var lines = await b.Maker.Get<List<StatementLineResponse>>(b.Url($"/bank-accounts/{bank.Id}/statement-lines"));
        Assert.Contains(lines, l => l is { Amount: 50_000m } && l.Date == new DateOnly(2026, 1, 21) && l.Description == "Transfer from C100, January");
        Assert.Contains(lines, l => l is { Amount: -350m, Balance: 49_650m } && l.Date == new DateOnly(2026, 1, 31));
    }

    [Fact]
    public async Task Budget_lines_import_from_the_workbook_template()
    {
        var b = await TemplateBooks.Create(factory);
        var budget = await b.Maker.Post<BudgetResponse>(b.Url("/budgets"), new BudgetRequest(b.Year.Id, BudgetKind.Budget, "FY2026"), HttpStatusCode.Created);

        using var template = await b.Maker.GetAsync(b.Url("/budgets/template.xlsx"));
        Assert.Equal(Spreadsheet.ContentType, template.Content.Headers.ContentType?.MediaType);
        using var workbook = new XLWorkbook(await template.Content.ReadAsStreamAsync());
        var sheet = workbook.Worksheet(1);
        Assert.Equal("account_code", sheet.Cell(1, 1).GetText());
        Assert.Equal("@", sheet.Column(1).Style.NumberFormat.Format);
        // Fill the template as a user would: an annual figure for sales, monthly figures for rent.
        var annual = sheet.Row(1).CellsUsed().Single(c => c.GetText() == "annual").Address.ColumnNumber;
        sheet.Cell(2, 1).Value = "4100";
        sheet.Cell(2, annual).Value = 120_000;
        sheet.Cell(3, 1).Value = "6200";
        for (var p = 1; p <= 12; p++) sheet.Cell(3, 5 + p).Value = 0.1 + 0.2 + 499.7;
        using var filled = new MemoryStream();
        workbook.SaveAs(filled);

        await Read<BudgetResponse>(await Upload(b.Maker, b.Url($"/budgets/{budget.Id}/import"), filled.ToArray(), "budget.xlsx"), HttpStatusCode.OK);
        var imported = await b.Maker.Get<BudgetResponse>(b.Url($"/budgets/{budget.Id}"));
        Assert.Equal((120_000m, 6_000m), (imported.Income, imported.Expenses));
    }

    [Fact]
    public async Task Old_xls_files_and_mislabelled_files_are_refused_with_a_way_forward()
    {
        var b = await TemplateBooks.Create(factory);
        byte[] xls = [0xD0, 0xCF, 0x11, 0xE0, 0xA1, 0xB1, 0x1A, 0xE1, 0, 0, 0, 0];
        var response = await Upload(b.Maker, b.Url("/imports?kind=Customers"), xls, "customers.xls");
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Contains("Save it as an Excel workbook (.xlsx) or as CSV", await response.Content.ReadAsStringAsync());

        response = await Upload(b.Maker, b.Url("/imports?kind=Customers"), "code,name\n"u8.ToArray(), "customers.xlsx");
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);

        // A zip that is not a workbook.
        using var zip = new MemoryStream();
        using (var archive = new System.IO.Compression.ZipArchive(zip, System.IO.Compression.ZipArchiveMode.Create, leaveOpen: true))
            using (var writer = new StreamWriter(archive.CreateEntry("hello.txt").Open())) writer.Write("hello");
        response = await Upload(b.Maker, b.Url("/imports?kind=Customers"), zip.ToArray(), "customers.xlsx");
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Contains("could not be read", await response.Content.ReadAsStringAsync());

        using var template = await b.Maker.GetAsync(b.Url("/imports/templates/Customers?format=xlsx"));
        using var workbook = new XLWorkbook(await template.Content.ReadAsStreamAsync());
        Assert.Equal(ImportService_Headings(), workbook.Worksheet(1).Row(1).CellsUsed().Select(c => c.GetText()).ToList());
    }

    private static List<string> ImportService_Headings() =>
        Infrastructure.Services.Migration.ImportService.Headings(ImportKind.Customers).ToList();

    [Fact]
    public void Conversion_keeps_row_numbers_quotes_text_and_drops_floating_point_noise()
    {
        var bytes = Workbook(
            ["a", "b", "c"],
            [null, null, null],
            ["x, \"quoted\"", 0.1 + 0.2, new DateTime(2026, 3, 1)],
            ["=1/0", 1234567.891, "TRUE"]);
        var csv = Spreadsheet.ToCsv(new MemoryStream(bytes), 100);
        Assert.Equal("a,b,c\r\n,,\r\n\"x, \"\"quoted\"\"\",0.3,2026-03-01\r\n#DIV/0!,1234567.891,TRUE\r\n", csv);

        var many = Workbook(Enumerable.Range(0, 12).Select(i => new object?[] { i }).ToArray());
        Assert.Equal("validation", Assert.Throws<DomainException>(() => Spreadsheet.ToCsv(new MemoryStream(many), 10)).Code);
    }
}
