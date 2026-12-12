using System.Collections.Concurrent;
using System.Net;
using System.Net.Http.Headers;
using ClosedXML.Excel;
using Ecosys.Finance.Api.Auth;
using Ecosys.Finance.Api.Contracts;
using Ecosys.Finance.Api.Controllers;
using Ecosys.Finance.Domain.Messaging;
using Ecosys.Finance.Infrastructure.Services;
using Ecosys.Finance.Infrastructure.Services.Messaging;
using Ecosys.Finance.Infrastructure.Services.Trade;
using Ecosys.Finance.Infrastructure.Tenancy;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using PdfSharp.Pdf.IO;
using static Ecosys.Finance.IntegrationTests.TradeBooks;

namespace Ecosys.Finance.IntegrationTests;

public sealed class RecordingEmailSender : IEmailSender
{
    public ConcurrentQueue<OutgoingEmail> Sent { get; } = new();

    public Task SendAsync(OutgoingEmail email, CancellationToken ct)
    {
        Sent.Enqueue(email);
        return Task.CompletedTask;
    }
}

public sealed class RecordingMailFixture : IAsyncDisposable
{
    public RecordingEmailSender Sender { get; } = new();
    public FinanceApiFactory Factory { get; }

    public RecordingMailFixture() =>
        Factory = new FinanceApiFactory { ConfigureTestServices = s => s.Replace(ServiceDescriptor.Singleton<IEmailSender>(Sender)) };

    public ValueTask DisposeAsync() => Factory.DisposeAsync();
}

/// <summary>PDF and Excel exports, invoice and statement PDFs, and attachments.</summary>
public sealed class ExportsAndAttachmentsTests(RecordingMailFixture fixture) : IClassFixture<RecordingMailFixture>
{
    private FinanceApiFactory Factory => fixture.Factory;

    private static async Task<byte[]> Bytes(HttpClient client, string url, string contentType)
    {
        using var response = await client.GetAsync(url);
        var body = await response.Content.ReadAsByteArrayAsync();
        Assert.True(response.IsSuccessStatusCode, $"GET {url}: {(int)response.StatusCode} {System.Text.Encoding.UTF8.GetString(body)}");
        Assert.Equal(contentType, response.Content.Headers.ContentType?.MediaType);
        return body;
    }

    private static int PdfPages(byte[] pdf)
    {
        Assert.Equal("%PDF-"u8.ToArray(), pdf[..5]);
        using var stream = new MemoryStream(pdf);
        return PdfReader.Open(stream, PdfDocumentOpenMode.Import).PageCount;
    }

    [Fact]
    public async Task Every_report_exports_to_pdf_and_excel_with_typed_amounts()
    {
        var b = await TemplateBooks.Create(Factory);
        var customer = await b.Customer("C100");
        await b.Invoice(customer, Jan10, Line(b.Account("4200"), 2, 50_000m, b.Tax("VAT16")));

        var xlsx = await Bytes(b.Maker, b.Url("/exports/trial-balance.xlsx?asOf=2026-12-31&from=2026-01-01"), "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet");
        using (var workbook = new XLWorkbook(new MemoryStream(xlsx)))
        {
            var sheet = workbook.Worksheets.First();
            Assert.Equal("Trial balance", sheet.Cell(2, 1).GetString());
            var receivables = sheet.RowsUsed().Single(r => r.Cell(1).GetString() == "1200");
            Assert.Equal(116_000m, receivables.Cell(5).GetValue<decimal>());
            var total = sheet.RowsUsed().Single(r => r.Cell(2).GetString() == "Total");
            Assert.Equal(total.Cell(5).GetValue<decimal>(), total.Cell(6).GetValue<decimal>());
        }

        string[] urls =
        [
            "trial-balance.pdf?asOf=2026-12-31", "profit-and-loss.pdf?from=2026-01-01&to=2026-12-31", "balance-sheet.pdf?asOf=2026-12-31",
            "cash-flow.pdf?from=2026-01-01&to=2026-12-31", "ageing.pdf?asOf=2026-12-31&ledger=Receivables", "ageing.xlsx?asOf=2026-12-31&ledger=Payables",
            "vat-return.pdf?from=2026-01-01&to=2026-01-31", "withholdings.xlsx?from=2026-01-01&to=2026-12-31",
            $"account-ledger.pdf?accountId={b.Account("1200")}&from=2026-01-01&to=2026-12-31",
        ];
        foreach (var url in urls)
        {
            var pdf = url.Contains(".pdf");
            var file = await Bytes(b.Maker, b.Url($"/exports/{url}"), pdf ? "application/pdf" : "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet");
            if (pdf) Assert.True(PdfPages(file) >= 1);
            else Assert.Equal("PK"u8.ToArray(), file[..2]);
        }

        Assert.Equal("validation", await b.Maker.Fails(HttpMethod.Get, b.Url("/exports/balance-sheet.pdf"), null, HttpStatusCode.BadRequest));
        Assert.Equal("validation", await b.Maker.Fails(HttpMethod.Get, b.Url("/exports/balance-sheet.docx?asOf=2026-12-31"), null, HttpStatusCode.BadRequest));
        await b.Maker.Fails(HttpMethod.Get, b.Url("/exports/payroll.pdf?asOf=2026-12-31"), null, HttpStatusCode.NotFound);
    }

    [Fact]
    public async Task Invoice_and_statement_pdfs_are_attached_when_the_outbox_sends()
    {
        var b = await TemplateBooks.Create(Factory);
        var customer = await b.Maker.Post<PartyResponse>(b.Url("/customers"), new CreatePartyRequest("C200", "Kamau Traders", "KES",
            Email: "accounts@kamau.example", TaxPin: "P051234567X"), HttpStatusCode.Created);
        var lines = Enumerable.Range(1, 60).Select(i => Line(b.Account("4100"), i, 100m, b.Tax("VAT16"))).ToArray();
        var invoice = await b.Invoice(customer, Jan10, lines);
        Assert.True(PdfPages(await Bytes(b.Maker, b.Url($"/sales-invoices/{invoice.Id}/pdf"), "application/pdf")) >= 2);
        PdfPages(await Bytes(b.Maker, b.Url($"/customers/{customer.Id}/statement.pdf?from=2026-01-01&to=2026-01-31"), "application/pdf"));
        await b.Maker.Fails(HttpMethod.Get, b.Url($"/bills/{invoice.Id}/pdf"), null, HttpStatusCode.NotFound);

        await b.Maker.Post<EmailResponse>(b.Url($"/sales-invoices/{invoice.Id}/send"), new SendDocumentRequest(null));
        await b.Maker.Post<EmailResponse>(b.Url($"/customers/{customer.Id}/send-statement"),
            new SendStatementRequest(new DateOnly(2026, 1, 1), new DateOnly(2026, 1, 31), null));

        await using (var scope = Factory.Services.CreateAsyncScope())
        {
            scope.ServiceProvider.GetRequiredService<TenantScope>().Enter(b.TenantId, "scheduler");
            Assert.Equal(2, await scope.ServiceProvider.GetRequiredService<EmailService>().ProcessDueAsync(default));
        }
        var sent = fixture.Sender.Sent.Where(e => e.To == "accounts@kamau.example").ToList();
        Assert.Equal(2, sent.Count);
        Assert.All(sent, e => Assert.Equal("application/pdf", e.Attachments.Single().ContentType));
        Assert.Contains(sent, e => e.Attachments[0].FileName == $"{invoice.Number}.pdf");
        Assert.Contains(sent, e => e.Attachments[0].FileName.StartsWith("statement-C200-", StringComparison.Ordinal));
        Assert.All(sent, e => PdfPages(e.Attachments[0].Content));
        var emails = await b.Maker.Get<PagedResponse<EmailResponse>>(b.Url("/emails"));
        Assert.All(emails.Items, e => Assert.Equal(EmailStatus.Sent, e.Status));
    }

    private static MultipartFormDataContent Upload(string entityType, Guid entityId, string fileName, byte[] content, string claimedType)
    {
        var form = new MultipartFormDataContent { { new StringContent(entityType), "entityType" }, { new StringContent(entityId.ToString()), "entityId" } };
        var file = new ByteArrayContent(content);
        file.Headers.ContentType = new MediaTypeHeaderValue(claimedType);
        form.Add(file, "file", fileName);
        return form;
    }

    private static async Task<(HttpStatusCode Status, string Body)> PostForm(HttpClient client, string url, MultipartFormDataContent form)
    {
        using var response = await client.PostAsync(url, form);
        return (response.StatusCode, await response.Content.ReadAsStringAsync());
    }

    [Fact]
    public async Task Attachments_are_checked_by_content_kept_on_removal_and_served_safely()
    {
        var b = await TemplateBooks.Create(Factory);
        var journal = await b.Maker.Post<JournalResponse>(b.Url("/journals"), new JournalDraftRequest(Jan10, "Office rent", null,
            [new JournalLineRequest(b.Account("6200"), 30_000m, 0m), new JournalLineRequest(b.Account("1110"), 0m, 30_000m)]), HttpStatusCode.Created);
        var pdf = "%PDF-1.4\n% lease agreement\n"u8.ToArray();

        var (status, body) = await PostForm(b.Maker, b.Url("/attachments"), Upload("journals", journal.Id, "../../Lease <2026>.pdf", pdf, "text/html"));
        Assert.Equal(HttpStatusCode.Created, status);
        var attachment = System.Text.Json.JsonSerializer.Deserialize<AttachmentResponse>(body, Api.Json)!;
        Assert.Equal(("Lease 2026.pdf", "application/pdf", (long)pdf.Length), (attachment.FileName, attachment.ContentType, attachment.Size));
        Assert.Equal(Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(pdf)), attachment.Sha256);

        // HTML renamed to .pdf, a zip, and a script are all refused.
        foreach (var (name, content) in new[] { ("invoice.pdf", "<html><script>alert(1)</script>"u8.ToArray()),
                     ("archive.zip", "PK\x03\x04rest"u8.ToArray()), ("run.txt", new byte[] { 0x4D, 0x5A, 0x00, 0x01 }) })
        {
            (status, body) = await PostForm(b.Maker, b.Url("/attachments"), Upload("journals", journal.Id, name, content, "application/pdf"));
            Assert.True(status == HttpStatusCode.UnprocessableEntity && body.Contains("unsupported_file"), body);
        }
        (status, _) = await PostForm(b.Maker, b.Url("/attachments"), Upload("journals", Guid.NewGuid(), "x.pdf", pdf, "application/pdf"));
        Assert.Equal(HttpStatusCode.NotFound, status);
        (status, _) = await PostForm(b.Maker, b.Url("/attachments"), Upload("payroll", journal.Id, "x.pdf", pdf, "application/pdf"));
        Assert.Equal(HttpStatusCode.NotFound, status);
        (status, body) = await PostForm(b.Maker, b.Url("/attachments"), Upload("journals", journal.Id, "big.pdf",
            [.. "%PDF-"u8, .. new byte[10 * 1024 * 1024]], "application/pdf"));
        Assert.True(status == HttpStatusCode.RequestEntityTooLarge, body);

        var viewer = Factory.ClientFor(b.TenantId, "viewer@example.test", Permissions.LedgerView);
        (status, _) = await PostForm(viewer, b.Url("/attachments"), Upload("journals", journal.Id, "x.pdf", pdf, "application/pdf"));
        Assert.Equal(HttpStatusCode.Forbidden, status);

        using (var download = await viewer.GetAsync(b.Url($"/attachments/{attachment.Id}/content")))
        {
            Assert.Equal(pdf, await download.Content.ReadAsByteArrayAsync());
            Assert.Equal("nosniff", download.Headers.GetValues("X-Content-Type-Options").Single());
            Assert.Equal("attachment", download.Content.Headers.ContentDisposition?.DispositionType);
        }
        using (var inline = await viewer.GetAsync(b.Url($"/attachments/{attachment.Id}/content?inline=true")))
            Assert.Equal("inline", inline.Content.Headers.ContentDisposition?.DispositionType);

        var list = await viewer.Get<List<AttachmentResponse>>(b.Url($"/attachments?entityType=journals&entityId={journal.Id}"));
        Assert.Equal(attachment.Id, list.Single().Id);

        // Another tenant cannot see it.
        var other = await TemplateBooks.Create(Factory);
        await other.Maker.Fails(HttpMethod.Get, other.Url($"/attachments/{attachment.Id}/content"), null, HttpStatusCode.NotFound);

        var removed = await b.Maker.Post<AttachmentResponse>(b.Url($"/attachments/{attachment.Id}/remove"), new RemoveAttachmentRequest("Wrong lease"));
        Assert.Equal("Wrong lease", removed.RemovalReason);
        Assert.Empty(await viewer.Get<List<AttachmentResponse>>(b.Url($"/attachments?entityType=journals&entityId={journal.Id}")));
        Assert.Single(await viewer.Get<List<AttachmentResponse>>(b.Url($"/attachments?entityType=journals&entityId={journal.Id}&includeRemoved=true")));
        Assert.Equal("already_removed", await b.Maker.Fails(HttpMethod.Post, b.Url($"/attachments/{attachment.Id}/remove"), new RemoveAttachmentRequest("Again"), HttpStatusCode.Conflict));
    }
}
