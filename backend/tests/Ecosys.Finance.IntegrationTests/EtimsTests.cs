using System.Collections.Concurrent;
using System.Net;
using Ecosys.Finance.Api.Contracts;
using Ecosys.Finance.Api.Controllers;
using Ecosys.Finance.Domain.Tax;
using Ecosys.Finance.Infrastructure.Services.Etims;
using Ecosys.Finance.Infrastructure.Services.Trade;
using Ecosys.Finance.Infrastructure.Tenancy;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using static Ecosys.Finance.IntegrationTests.TradeBooks;

namespace Ecosys.Finance.IntegrationTests;

/// <summary>A KRA stand-in the tests can make fail, reject or report duplicates, per eTIMS invoice number.</summary>
public sealed class FakeEtimsClient : IEtimsClient
{
    public ConcurrentDictionary<long, Queue<Func<EtimsResult>>> Scripts { get; } = new();
    public ConcurrentQueue<EtimsSaleRequest> Submitted { get; } = new();
    public ConcurrentQueue<EtimsSaleRequest> Lookups { get; } = new();

    public void Script(string deviceSerial, long invoiceNumber, params Func<EtimsResult>[] steps) =>
        Scripts[Key(deviceSerial, invoiceNumber)] = new Queue<Func<EtimsResult>>(steps);

    public Task<EtimsResult> SubmitSaleAsync(EtimsSaleRequest request, CancellationToken ct)
    {
        Submitted.Enqueue(request);
        if (Scripts.TryGetValue(Key(request.DeviceSerial, request.InvoiceNumber), out var steps) && steps.TryDequeue(out var step))
            return Task.FromResult(step());
        return Task.FromResult(Signed(request));
    }

    public Task<EtimsResult> LookupSaleAsync(EtimsSaleRequest request, CancellationToken ct)
    {
        Lookups.Enqueue(request);
        return Task.FromResult(Signed(request));
    }

    public static EtimsResult Signed(EtimsSaleRequest request) =>
        new(EtimsOutcome.Signed, $"RCPT-{request.InvoiceNumber}", $"SIG-{request.DeviceSerial}-{request.InvoiceNumber}", null, "{}");

    // Device serials are unique per test, so scripts never collide across tests.
    private static long Key(string serial, long number) => HashCode.Combine(serial, number);
}

public sealed class EtimsFixture : IAsyncDisposable
{
    public FakeEtimsClient Client { get; } = new();
    public FinanceApiFactory Factory { get; }

    public EtimsFixture() =>
        Factory = new FinanceApiFactory { ConfigureTestServices = s => s.Replace(ServiceDescriptor.Singleton<IEtimsClient>(Client)) };

    public ValueTask DisposeAsync() => Factory.DisposeAsync();
}

public sealed class EtimsTests(EtimsFixture fixture) : IClassFixture<EtimsFixture>
{
    private FinanceApiFactory Factory => fixture.Factory;
    private FakeEtimsClient Kra => fixture.Client;

    [Fact]
    public async Task Posted_invoice_is_queued_with_its_own_number_and_signed_by_the_outbox()
    {
        var (b, serial) = await Books();
        var customer = await b.Customer("C001");
        var invoice = await b.Invoice(customer, Jan10,
            Line(b.Account("4200"), 2, 1_000m, b.Tax("VAT16")),
            Line(b.Account("4100"), 1, 500m, b.Tax("VAT0")));

        Assert.Equal((EtimsStatus.Pending, 1L), (invoice.EtimsStatus, invoice.EtimsInvoiceNumber));
        var queued = (await b.Maker.Get<List<EtimsSubmissionResponse>>(b.Url("/etims/submissions"))).Single();
        Assert.Equal((invoice.Id, EtimsStatus.Pending, 0), (queued.DocumentId, queued.Status, queued.Attempts));

        Assert.Equal(1, await ProcessDue(b));

        var sent = Kra.Submitted.Single(r => r.DeviceSerial == serial);
        Assert.Equal(("S", "P051111111A", 1L, 2_820m), (sent.ReceiptType, sent.Tin, sent.InvoiceNumber, sent.TotalAmount));
        Assert.Equal(2, sent.Items.Count);

        var signed = await b.Maker.Get<TradeDocumentResponse>(b.Url($"/sales-invoices/{invoice.Id}"));
        Assert.Equal((EtimsStatus.Signed, "RCPT-1", $"SIG-{serial}-1"), (signed.EtimsStatus, signed.EtimsReceiptNumber, signed.EtimsSignature));

        // Nothing left to send: running the outbox again sends nothing.
        Assert.Equal(0, await ProcessDue(b));
        Assert.Single(Kra.Submitted, r => r.DeviceSerial == serial);
        var status = await b.Maker.Get<EtimsQueueStatus>(b.Url("/etims/status"));
        Assert.Equal((0, 0, 0), (status.Pending, status.NeedsAttention, status.Rejected));
    }

    [Fact]
    public async Task Unavailable_kra_is_retried_with_backoff_and_a_duplicate_is_looked_up_not_resent()
    {
        var (b, serial) = await Books();
        Kra.Script(serial, 1,
            () => throw new HttpRequestException("KRA unavailable"),
            () => new EtimsResult(EtimsOutcome.Duplicate, null, null, "Invoice number already exists", "{}"));
        var customer = await b.Customer("C002");
        var invoice = await b.Invoice(customer, Jan10, Line(b.Account("4200"), 1, 1_000m, b.Tax("VAT16")));

        Assert.Equal(1, await ProcessDue(b));
        var failed = (await b.Maker.Get<List<EtimsSubmissionResponse>>(b.Url("/etims/submissions"))).Single();
        Assert.Equal((EtimsStatus.Pending, 1, "KRA unavailable"), (failed.Status, failed.Attempts, failed.LastError));
        Assert.True(failed.NextAttemptAt > DateTimeOffset.UtcNow.AddSeconds(30), "The next attempt waits for the backoff.");
        Assert.Equal(0, await ProcessDue(b));

        // The earlier attempt did reach KRA: the retry finds the invoice there and records its signature.
        var retried = await b.Maker.Post<EtimsSubmissionResponse>(b.Url($"/etims/submissions/{failed.Id}/retry"), null);
        Assert.Equal((EtimsStatus.Signed, 2, "RCPT-1"), (retried.Status, retried.Attempts, retried.ReceiptNumber));
        Assert.Single(Kra.Lookups, r => r.DeviceSerial == serial);
        Assert.Equal(2, Kra.Submitted.Count(r => r.DeviceSerial == serial));
        // Every attempt carried the same request, fixed when the invoice was posted.
        Assert.Single(Kra.Submitted.Where(r => r.DeviceSerial == serial).Select(r => r.ToJson()).Distinct());
        Assert.Equal(EtimsStatus.Signed, (await b.Maker.Get<TradeDocumentResponse>(b.Url($"/sales-invoices/{invoice.Id}"))).EtimsStatus);
    }

    [Fact]
    public async Task Rejection_needs_attention_and_is_not_retried()
    {
        var (b, serial) = await Books();
        Kra.Script(serial, 1, () => new EtimsResult(EtimsOutcome.Rejected, null, null, "Invalid buyer PIN", "{}"));
        var customer = await b.Customer("C003");
        var invoice = await b.Invoice(customer, Jan10, Line(b.Account("4200"), 1, 1_000m, b.Tax("VAT16")));

        await ProcessDue(b);
        var rejected = (await b.Maker.Get<List<EtimsSubmissionResponse>>(b.Url("/etims/submissions?needsAttention=true"))).Single();
        Assert.Equal((EtimsStatus.Rejected, "Invalid buyer PIN", true), (rejected.Status, rejected.LastError, rejected.NeedsAttention));
        Assert.Equal(1, (await b.Maker.Get<EtimsQueueStatus>(b.Url("/etims/status"))).Rejected);

        await b.Maker.Fails(HttpMethod.Post, b.Url($"/etims/submissions/{rejected.Id}/retry"), null, HttpStatusCode.Conflict);
        // KRA has seen the invoice: it cannot be voided, only corrected by a credit note.
        await b.Maker.Fails(HttpMethod.Post, b.Url($"/sales-invoices/{invoice.Id}/void"),
            new VoidRequest("Wrong customer", Jan10), HttpStatusCode.UnprocessableEntity);
    }

    [Fact]
    public async Task Credit_note_waits_for_its_invoice_signature_and_references_it()
    {
        var (b, serial) = await Books();
        Kra.Script(serial, 1, () => throw new TimeoutException("KRA timed out"));
        var customer = await b.Customer("C004");
        var invoice = await b.Invoice(customer, Jan10, Line(b.Account("4200"), 1, 1_000m, b.Tax("VAT16")));
        var draft = await b.Maker.Post<TradeDocumentResponse>(b.Url("/sales-credit-notes"),
            new TradeDocumentRequest(customer.Id, Jan10, [Line(b.Account("4200"), 1, 200m, b.Tax("VAT16"))], OriginalDocumentId: invoice.Id),
            HttpStatusCode.Created);
        var credit = await b.Maker.Post<TradeDocumentResponse>(b.Url($"/sales-credit-notes/{draft.Id}/post"), null);
        Assert.Equal(2L, credit.EtimsInvoiceNumber);

        // The invoice fails; the credit note is held back rather than sent ahead of it.
        Assert.Equal(2, await ProcessDue(b));
        Assert.DoesNotContain(Kra.Submitted, r => r.DeviceSerial == serial && r.InvoiceNumber == 2);
        var held = (await b.Maker.Get<List<EtimsSubmissionResponse>>(b.Url("/etims/submissions"))).Single(s => s.DocumentId == credit.Id);
        Assert.Equal((EtimsStatus.Pending, 0), (held.Status, held.Attempts));

        var invoiceSubmission = (await b.Maker.Get<List<EtimsSubmissionResponse>>(b.Url("/etims/submissions"))).Single(s => s.DocumentId == invoice.Id);
        await b.Maker.Post<EtimsSubmissionResponse>(b.Url($"/etims/submissions/{invoiceSubmission.Id}/retry"), null);
        var sent = await b.Maker.Post<EtimsSubmissionResponse>(b.Url($"/etims/submissions/{held.Id}/retry"), null);
        Assert.Equal(EtimsStatus.Signed, sent.Status);

        var request = Kra.Submitted.Single(r => r.DeviceSerial == serial && r.InvoiceNumber == 2);
        Assert.Equal(("R", 1L), (request.ReceiptType, request.OriginalInvoiceNumber));
    }

    [Fact]
    public async Task Invoice_never_sent_can_be_voided_and_its_submission_is_cancelled()
    {
        var (b, serial) = await Books();
        var customer = await b.Customer("C005");
        var invoice = await b.Invoice(customer, Jan10, Line(b.Account("4200"), 1, 1_000m, b.Tax("VAT16")));

        var voided = await b.Maker.Post<TradeDocumentResponse>(b.Url($"/sales-invoices/{invoice.Id}/void"), new VoidRequest("Duplicate entry", Jan10));
        Assert.Equal(EtimsStatus.Cancelled, voided.EtimsStatus);
        Assert.Equal(EtimsStatus.Cancelled, (await b.Maker.Get<List<EtimsSubmissionResponse>>(b.Url("/etims/submissions"))).Single().Status);
        Assert.Equal(0, await ProcessDue(b));
        Assert.DoesNotContain(Kra.Submitted, r => r.DeviceSerial == serial);
    }

    [Fact]
    public async Task Without_etims_enabled_invoices_are_not_queued()
    {
        var b = await TemplateBooks.Create(Factory);
        var invoice = await b.Invoice(await b.Customer("C006"), Jan10, Line(b.Account("4200"), 1, 1_000m, b.Tax("VAT16")));
        Assert.Equal((EtimsStatus.NotRequired, (long?)null), (invoice.EtimsStatus, invoice.EtimsInvoiceNumber));
        Assert.Empty(await b.Maker.Get<List<EtimsSubmissionResponse>>(b.Url("/etims/submissions")));
    }

    private async Task<(TemplateBooks Books, string Serial)> Books()
    {
        var b = await TemplateBooks.Create(Factory);
        var serial = $"KRACU{Guid.NewGuid():N}"[..20];
        var settings = await b.Maker.Send<EtimsSettingsResponse>(HttpMethod.Put, b.Url("/etims/settings"), new EtimsSettingsRequest(true, "00", serial), HttpStatusCode.OK);
        Assert.Equal((true, 1L), (settings.Enabled, settings.NextInvoiceNumber));
        return (b, serial);
    }

    /// <summary>One pass of the outbox for this tenant, as the background service runs it.</summary>
    private async Task<int> ProcessDue(TemplateBooks b)
    {
        await using var scope = Factory.Services.CreateAsyncScope();
        scope.ServiceProvider.GetRequiredService<TenantScope>().Enter(b.TenantId, "system:etims");
        return await scope.ServiceProvider.GetRequiredService<EtimsService>().ProcessDueAsync(CancellationToken.None);
    }
}
