using System.Net;
using System.Text.Json;
using Ecosys.Finance.Api.Auth;
using Ecosys.Finance.Api.Contracts;
using Ecosys.Finance.Api.Controllers;
using Ecosys.Finance.Domain.Messaging;
using Ecosys.Finance.Domain.Privacy;
using Ecosys.Finance.Infrastructure.Services;
using Ecosys.Finance.Infrastructure.Services.Privacy;
using Ecosys.Finance.Infrastructure.Services.Trade;
using Npgsql;
using static Ecosys.Finance.IntegrationTests.TradeBooks;

namespace Ecosys.Finance.IntegrationTests;

internal static class PrivacyBooks
{
    public static Task<PartyResponse> Person(this TemplateBooks b, string code, string name) =>
        b.Maker.Post<PartyResponse>(b.Url("/customers"), new CreatePartyRequest(code, name, "KES", TaxPin: "A012345678Z",
            Email: $"{code.ToLowerInvariant()}@example.test", Phone: "+254712345678", Address: "Moi Avenue, Nairobi"), HttpStatusCode.Created);

    public static async Task<List<AuditEntryResponse>> History(this TemplateBooks b, string entityType, Guid id) =>
        await b.Maker.Get<List<AuditEntryResponse>>($"/api/v1/audit?entityType={entityType}&entityId={id}&take=1000");
}

/// <summary>Data subject requests within the retention period: copies and contact erasure, never the tax record.</summary>
public sealed class PrivacyTests(FinanceApiFactory factory) : IClassFixture<FinanceApiFactory>
{
    [Fact]
    public async Task A_customer_gets_a_copy_and_can_have_contact_details_erased_but_not_the_tax_record()
    {
        var b = await TemplateBooks.Create(factory);
        var wanjiru = await b.Person("WK01", "Wanjiru Kamau");
        var invoice = await b.Invoice(wanjiru, new DateOnly(2026, 3, 2), Line(b.Account("4200"), 1, 10_000m, b.Tax("VAT16")));
        var email = await b.Maker.Post<EmailResponse>(b.Url($"/sales-invoices/{invoice.Id}/send"), new SendDocumentRequest(null));
        Assert.Equal("wk01@example.test", email.To);

        var export = await b.Maker.Get<JsonElement>(b.Url($"/privacy/parties/{wanjiru.Id}/export"));
        Assert.Equal("Wanjiru Kamau", export.GetProperty("party").GetProperty("name").GetString());
        Assert.Equal("+254712345678", export.GetProperty("party").GetProperty("phone").GetString());
        Assert.Equal(1, export.GetProperty("documents").GetArrayLength());
        Assert.Equal("wk01@example.test", export.GetProperty("emails")[0].GetProperty("to").GetString());
        Assert.NotEqual(0, export.GetProperty("history").GetArrayLength());

        // Anonymising is refused while the records must be kept; the reason gives the date.
        var retention = await b.Maker.Get<RetentionStatus>(b.Url($"/privacy/parties/{wanjiru.Id}/retention"));
        Assert.Equal((new DateOnly(2026, 3, 2), new DateOnly(2033, 12, 31), false), (retention.LastActivity, retention.RetainUntil, retention.CanAnonymise));
        Assert.Equal("retention_period", await b.Maker.Fails(HttpMethod.Post, b.Url($"/privacy/parties/{wanjiru.Id}/erase"),
            new ErasureRequest(ErasureMode.Full, "Customer asked to be forgotten"), HttpStatusCode.UnprocessableEntity));
        Assert.Equal("validation", await b.Maker.Fails(HttpMethod.Post, b.Url($"/privacy/parties/{wanjiru.Id}/erase"),
            new ErasureRequest(ErasureMode.ContactDetails, " "), HttpStatusCode.BadRequest));

        var erased = await b.Maker.Post<ErasureResult>(b.Url($"/privacy/parties/{wanjiru.Id}/erase"),
            new ErasureRequest(ErasureMode.ContactDetails, "Customer request by email, 4 Dec"));
        Assert.Equal((ErasureMode.ContactDetails, 1), (erased.Mode, erased.Emails));
        Assert.True(erased.AuditEntries >= 2);

        var party = await b.Maker.Get<PartyResponse>(b.Url($"/customers/{wanjiru.Id}"));
        Assert.Equal(("Wanjiru Kamau", "A012345678Z", null, null, null, true), (party.Name, party.TaxPin, party.Email, party.Phone, party.Address, party.IsActive));
        var queued = await b.Maker.Get<PagedResponse<EmailResponse>>(b.Url($"/emails?relatedId={invoice.Id}"));
        Assert.Equal((EmailMessage.Erased, EmailMessage.Erased, EmailStatus.Cancelled), (queued.Items.Single().To, queued.Items.Single().Subject, queued.Items.Single().Status));

        // The history keeps who changed what and when, but the old contact details are gone from it; the name and PIN stay.
        var history = await b.History("Party", wanjiru.Id);
        Assert.DoesNotContain(history, h => h.Changes.Contains("wk01@example.test") || h.Changes.Contains("+254712345678") || h.Changes.Contains("Moi Avenue"));
        Assert.Contains(history, h => h.Changes.Contains("Wanjiru Kamau"));
        Assert.Contains(history, h => h.Changes.Contains("[erased]"));
        var emailHistory = await b.History("EmailMessage", email.Id);
        Assert.DoesNotContain(emailHistory, h => h.Changes.Contains("wk01@example.test"));

        // The invoice and its posting are untouched.
        var after = await b.Maker.Get<TradeDocumentResponse>(b.Url($"/sales-invoices/{invoice.Id}"));
        Assert.Equal((invoice.Number, 11_600m), (after.Number, after.Total));
        Assert.Equal(11_600m, await b.Net("1200"));

        var register = await b.Maker.Get<List<PrivacyRequestResponse>>(b.Url("/privacy/requests"));
        Assert.Equal([PrivacyAction.ContactErasure, PrivacyAction.Export], register.Select(r => r.Action));
        Assert.All(register, r => Assert.Equal(wanjiru.Id.ToString(), r.SubjectRef));
        Assert.Equal("Customer request by email, 4 Dec", register[0].Reason);
        Assert.Matches(@"^1 email, \d+ history entries\.$", register[0].Summary);
    }

    [Fact]
    public async Task A_user_gets_a_copy_and_only_the_privacy_role_may_act()
    {
        var b = await TemplateBooks.Create(factory);
        await b.Post("rent", new DateOnly(2026, 2, 1), new JournalLineRequest(b.Account("6200"), 5_000m, 0m), new JournalLineRequest(b.Account("1110"), 0m, 5_000m));
        var export = await b.Maker.Get<UserExport>(b.Url("/privacy/users/export?userId=maker@example.test"));
        Assert.Equal("maker@example.test", export.UserId);
        Assert.Contains(export.Actions, a => a.EntityType == "JournalEntry");
        Assert.All(export.Actions, a => Assert.Null(a.Changes));
        Assert.False(export.ActionsTruncated);

        var accountant = factory.ClientFor(b.TenantId, "accountant@example.test", Permissions.LedgerView, Permissions.AuditView, Permissions.ReceivablesManage);
        await accountant.Fails(HttpMethod.Get, b.Url("/privacy/requests"), null, HttpStatusCode.Forbidden);
        await accountant.Fails(HttpMethod.Get, b.Url("/privacy/users/export?userId=maker@example.test"), null, HttpStatusCode.Forbidden);
        var dpo = factory.ClientFor(b.TenantId, "dpo@example.test", Permissions.PrivacyManage);
        Assert.Single(await dpo.Get<List<PrivacyRequestResponse>>(b.Url("/privacy/requests")));
    }

    [Fact]
    public async Task The_audit_trail_still_refuses_any_change_that_is_not_an_erasure()
    {
        var b = await TemplateBooks.Create(factory);
        var customer = await b.Person("AT01", "Audit Target");
        var entry = (await b.History("Party", customer.Id)).Single();
        await b.Maker.Get<JsonElement>(b.Url($"/privacy/parties/{customer.Id}/export"));

        await using var connection = new NpgsqlConnection(factory.AdminConnectionString);
        await connection.OpenAsync();
        async Task<string?> Try(string sql)
        {
            await using var transaction = await connection.BeginTransactionAsync();
            try
            {
                await using var command = new NpgsqlCommand($"SELECT set_config('app.tenant_id', '{b.TenantId}', true);\n{sql}", connection, transaction);
                command.Parameters.AddWithValue("id", entry.Id);
                await command.ExecuteNonQueryAsync();
                await transaction.RollbackAsync();
                return null;
            }
            catch (PostgresException e)
            {
                return e.MessageText;
            }
        }

        Assert.Equal("audit_entries is append-only.", await Try("UPDATE audit_entries SET changes = '{}' WHERE id = @id"));
        Assert.Equal("audit_entries is append-only.", await Try("DELETE FROM audit_entries WHERE id = @id"));
        // Even with the redaction switch on, a value may only become "[erased]": not something else, and no field may disappear.
        Assert.Equal("audit_entries is append-only.", await Try("""
            SELECT set_config('ecosys.audit_redaction', 'on', true);
            UPDATE audit_entries SET changes = jsonb_set(changes, '{Name,New}', '"Someone Else"') WHERE id = @id
            """));
        Assert.Equal("audit_entries is append-only.", await Try("""
            SELECT set_config('ecosys.audit_redaction', 'on', true);
            UPDATE audit_entries SET changes = changes - 'Name' WHERE id = @id
            """));
        Assert.Equal("audit_entries is append-only.", await Try("""
            SELECT set_config('ecosys.audit_redaction', 'on', true);
            UPDATE audit_entries SET user_id = 'someone@example.test', changes = jsonb_set(changes, '{Name,New}', '"[erased]"') WHERE id = @id
            """));
        Assert.Null(await Try("""
            SELECT set_config('ecosys.audit_redaction', 'on', true);
            UPDATE audit_entries SET changes = jsonb_set(changes, '{Name,New}', '"[erased]"') WHERE id = @id
            """));
        Assert.Equal("privacy_requests is append-only.", await Try("DELETE FROM privacy_requests"));
    }
}

public sealed class PrivacyRetentionFixture : IAsyncDisposable
{
    public FinanceApiFactory Factory { get; } = new();

    // No years beyond the end of the financial year, so last year's records are already past retention.
    public PrivacyRetentionFixture() => Factory.Settings["Privacy:RetentionYears"] = "0";

    public ValueTask DisposeAsync() => Factory.DisposeAsync();
}

/// <summary>Anonymisation once the retention period is over: nothing identifies the party, the ledger is unchanged.</summary>
public sealed class PrivacyAnonymisationTests(PrivacyRetentionFixture fixture) : IClassFixture<PrivacyRetentionFixture>
{
    [Fact]
    public async Task A_former_customer_past_retention_is_anonymised_and_the_books_do_not_move()
    {
        var b = await TemplateBooks.Create(fixture.Factory);
        await b.Maker.Post<FiscalYearResponse>(b.Url("/fiscal-years"), new CreateFiscalYearRequest("FY2025", new DateOnly(2025, 1, 1), new DateOnly(2025, 12, 31)),
            HttpStatusCode.Created);
        var former = await b.Person("OT01", "Otieno Traders");
        var owing = await b.Person("OW01", "Still Owing Ltd");
        var invoice = await b.Invoice(former, new DateOnly(2025, 6, 1), Line(b.Account("4200"), 1, 20_000m));
        await b.Receipt(former, new DateOnly(2025, 6, 20), b.Account("1110"), null, (invoice.Id, 20_000m));
        await b.Invoice(owing, new DateOnly(2025, 6, 1), Line(b.Account("4200"), 1, 5_000m));
        var trialBalance = (await b.Maker.Get<JsonElement>(b.Url("/reports/trial-balance?asOf=2026-12-31"))).ToString();

        // Still active: not offered for anonymisation until someone marks it inactive.
        Assert.Empty(await b.Maker.Get<List<ErasureCandidate>>(b.Url("/privacy/erasure-candidates")));
        foreach (var p in new[] { former, owing })
            await b.Maker.Send<PartyResponse>(HttpMethod.Put, b.Url($"/customers/{p.Id}"), new UpdatePartyRequest(p.Name, p.ControlAccountId, 30, p.TaxPin,
                p.Email, p.Phone, p.Address, null, null, null, IsActive: false), HttpStatusCode.OK);
        Assert.Equal([former.Id], (await b.Maker.Get<List<ErasureCandidate>>(b.Url("/privacy/erasure-candidates"))).Select(c => c.PartyId));

        Assert.Equal("open_items", await b.Maker.Fails(HttpMethod.Post, b.Url($"/privacy/parties/{owing.Id}/erase"),
            new ErasureRequest(ErasureMode.Full, "Retention period ended"), HttpStatusCode.UnprocessableEntity));

        var result = await b.Maker.Post<ErasureResult>(b.Url($"/privacy/parties/{former.Id}/erase"), new ErasureRequest(ErasureMode.Full, "Retention period ended"));
        Assert.Equal(ErasureMode.Full, result.Mode);

        var party = await b.Maker.Get<PartyResponse>(b.Url($"/customers/{former.Id}"));
        Assert.Equal(("Anonymised customer", null, null, null, false), (party.Name, party.TaxPin, party.Email, party.Phone, party.IsActive));
        Assert.StartsWith("ANON-", party.Code);
        Assert.NotNull(party.AnonymisedAt);

        var history = await b.History("Party", former.Id);
        Assert.DoesNotContain(history, h => h.Changes.Contains("Otieno") || h.Changes.Contains("OT01") || h.Changes.Contains("A012345678Z"));
        var export = (await b.Maker.Get<JsonElement>(b.Url($"/privacy/parties/{former.Id}/export"))).ToString();
        Assert.DoesNotContain("Otieno", export);
        Assert.Contains(invoice.Number!, export);

        // The ledger, the invoice and its receipt are exactly as they were.
        Assert.Equal(trialBalance, (await b.Maker.Get<JsonElement>(b.Url("/reports/trial-balance?asOf=2026-12-31"))).ToString());
        Assert.Equal(20_000m, (await b.Maker.Get<TradeDocumentResponse>(b.Url($"/sales-invoices/{invoice.Id}"))).Total);

        Assert.Equal("anonymised", await b.Maker.Fails(HttpMethod.Put, b.Url($"/customers/{former.Id}"), new UpdatePartyRequest("Otieno Traders",
            party.ControlAccountId, 30, null, null, null, null, null, null, null), HttpStatusCode.UnprocessableEntity));
        Assert.Equal("already_anonymised", await b.Maker.Fails(HttpMethod.Post, b.Url($"/privacy/parties/{former.Id}/erase"),
            new ErasureRequest(ErasureMode.Full, "Again"), HttpStatusCode.UnprocessableEntity));
        Assert.Empty(await b.Maker.Get<List<ErasureCandidate>>(b.Url("/privacy/erasure-candidates")));
    }
}
