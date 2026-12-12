using System.Net;
using System.Net.Http.Headers;
using Ecosys.Finance.Api.Contracts;
using Ecosys.Finance.Api.Controllers;
using Ecosys.Finance.Infrastructure.Services;
using Ecosys.Finance.Infrastructure.Services.Documents;
using Ecosys.Finance.Infrastructure.Tenancy;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;
using static Ecosys.Finance.IntegrationTests.TradeBooks;

namespace Ecosys.Finance.IntegrationTests;

public sealed class AttachmentRetentionTests(FinanceApiFactory factory) : IClassFixture<FinanceApiFactory>
{
    private static async Task<AttachmentResponse> Attach(TemplateBooks b, Guid journalId, string name)
    {
        using var form = new MultipartFormDataContent { { new StringContent("journals"), "entityType" }, { new StringContent(journalId.ToString()), "entityId" } };
        var file = new ByteArrayContent(System.Text.Encoding.UTF8.GetBytes($"%PDF-1.4\n% {name}\n"));
        file.Headers.ContentType = new MediaTypeHeaderValue("application/pdf");
        form.Add(file, "file", name);
        using var response = await b.Maker.PostAsync(b.Url("/attachments"), form);
        var text = await response.Content.ReadAsStringAsync();
        Assert.True(response.StatusCode == HttpStatusCode.Created, text);
        return System.Text.Json.JsonSerializer.Deserialize<AttachmentResponse>(text, Api.Json)!;
    }

    private async Task<int> PurgeAt(TemplateBooks b, DateTimeOffset now)
    {
        await using var scope = factory.Services.CreateAsyncScope();
        scope.ServiceProvider.GetRequiredService<TenantScope>().Enter(b.TenantId, "scheduler");
        return await scope.ServiceProvider.GetRequiredService<AttachmentRetentionJob>().PurgeDueAsync(now, CancellationToken.None);
    }

    private async Task<long> StoredFiles(TemplateBooks b)
    {
        await using var connection = new NpgsqlConnection(factory.AdminConnectionString);
        await connection.OpenAsync();
        await using var command = new NpgsqlCommand("SELECT count(*) FROM stored_files WHERE tenant_id = @t", connection);
        command.Parameters.AddWithValue("t", b.TenantId);
        return (long)(await command.ExecuteScalarAsync())!;
    }

    [Fact]
    public async Task Removed_files_are_deleted_after_retention_and_their_record_stays()
    {
        var b = await TemplateBooks.Create(factory);
        var journal = await b.Maker.Post<JournalResponse>(b.Url("/journals"), new JournalDraftRequest(Jan10, "Office rent", null,
            [new JournalLineRequest(b.Account("6200"), 30_000m, 0m), new JournalLineRequest(b.Account("1110"), 0m, 30_000m)]), HttpStatusCode.Created);
        var kept = await Attach(b, journal.Id, "lease.pdf");
        var removed = await Attach(b, journal.Id, "wrong-lease.pdf");
        await b.Maker.Post<AttachmentResponse>(b.Url($"/attachments/{removed.Id}/remove"), new RemoveAttachmentRequest("Wrong lease"));
        Assert.Equal(2, await StoredFiles(b));

        // Uploaded in 2026 and kept seven years: due from 1 January 2034, not before.
        var retainUntil = new DateTimeOffset(2033, 12, 31, 23, 59, 59, TimeSpan.Zero);
        Assert.Equal(0, await PurgeAt(b, DateTimeOffset.UtcNow));
        Assert.Equal(0, await PurgeAt(b, retainUntil.AddDays(-1)));
        Assert.Equal(1, await PurgeAt(b, retainUntil.AddDays(1)));
        Assert.Equal(0, await PurgeAt(b, retainUntil.AddDays(2)));
        Assert.Equal(1, await StoredFiles(b));

        var list = await b.Maker.Get<List<AttachmentResponse>>(b.Url($"/attachments?entityType=journals&entityId={journal.Id}&includeRemoved=true"));
        var purged = list.Single(a => a.Id == removed.Id);
        Assert.NotNull(purged.PurgedAt);
        Assert.Equal(removed.Sha256, purged.Sha256);
        Assert.Null(list.Single(a => a.Id == kept.Id).PurgedAt);
        Assert.Equal("attachment_purged", await b.Maker.Fails(HttpMethod.Get, b.Url($"/attachments/{removed.Id}/content"), null, HttpStatusCode.UnprocessableEntity));
        using var live = await b.Maker.GetAsync(b.Url($"/attachments/{kept.Id}/content"));
        Assert.Equal(HttpStatusCode.OK, live.StatusCode);
    }

    [Fact]
    public async Task The_database_refuses_a_missing_file_on_a_live_attachment()
    {
        var b = await TemplateBooks.Create(factory);
        var journal = await b.Maker.Post<JournalResponse>(b.Url("/journals"), new JournalDraftRequest(Jan10, "Rent", null,
            [new JournalLineRequest(b.Account("6200"), 1m, 0m), new JournalLineRequest(b.Account("1110"), 0m, 1m)]), HttpStatusCode.Created);
        var attachment = await Attach(b, journal.Id, "lease.pdf");

        await using var connection = new NpgsqlConnection(factory.AdminConnectionString);
        await connection.OpenAsync();
        await using var command = new NpgsqlCommand("UPDATE attachments SET storage_id = NULL, purged_at = now() WHERE id = @id", connection);
        command.Parameters.AddWithValue("id", attachment.Id);
        var error = await Assert.ThrowsAsync<PostgresException>(() => command.ExecuteNonQueryAsync());
        Assert.Equal("ck_attachments_purged", error.ConstraintName);
    }
}
