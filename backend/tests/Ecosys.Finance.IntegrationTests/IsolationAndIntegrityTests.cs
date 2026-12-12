using System.Net;
using Ecosys.Finance.Api.Contracts;
using Npgsql;
using static Ecosys.Finance.IntegrationTests.Books;

namespace Ecosys.Finance.IntegrationTests;

public sealed class IsolationAndIntegrityTests(FinanceApiFactory factory) : IClassFixture<FinanceApiFactory>
{
    private static readonly DateOnly June30 = new(2026, 6, 30);

    [Fact]
    public async Task Another_tenant_cannot_see_or_post_to_a_company()
    {
        var books = await Create(factory);
        var outsider = factory.ClientFor(Guid.NewGuid(), "outsider@example.test");

        Assert.Empty(await outsider.Get<List<CompanyResponse>>("/api/v1/companies"));
        await outsider.Fails(HttpMethod.Get, books.Url(), null, HttpStatusCode.NotFound);
        await outsider.Fails(HttpMethod.Get, books.Url("/accounts"), null, HttpStatusCode.NotFound);
        await outsider.Fails(HttpMethod.Post, books.Url("/postings"), books.SystemPosting("x", June30, 1m), HttpStatusCode.NotFound);
    }

    [Fact]
    public async Task Accounts_of_another_company_cannot_be_used()
    {
        var books = await Create(factory);
        var other = await books.Maker.Post<CompanyResponse>("/api/v1/companies",
            new Ecosys.Finance.Infrastructure.Services.CreateCompanyRequest("ACME-UG", "Acme Uganda", "UGX", null), HttpStatusCode.Created);

        var code = await books.Maker.Fails(HttpMethod.Post, $"/api/v1/companies/{other.Id}/journals",
            Journal(June30, "Cross-company", Dr(books.Rent, 10m), Cr(books.Cash, 10m)), HttpStatusCode.NotFound);
        Assert.Equal("not_found", code);
    }

    [Fact]
    public async Task Request_without_token_or_tenant_is_refused()
    {
        using var anonymous = factory.CreateClient();
        using var response = await anonymous.GetAsync("/api/v1/companies");
        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);

        using var health = await anonymous.GetAsync("/health");
        Assert.Equal(HttpStatusCode.OK, health.StatusCode);
    }

    [Fact]
    public async Task Database_refuses_changes_to_posted_journals_even_for_the_table_owner()
    {
        var books = await Create(factory);
        var posted = await books.Maker.Post<JournalResponse>(books.Url("/postings"), books.SystemPosting("db-1", June30, 100m), HttpStatusCode.Created);

        await using var connection = new NpgsqlConnection(factory.AdminConnectionString);
        await connection.OpenAsync();

        var update = await Assert.ThrowsAsync<PostgresException>(() =>
            Execute(connection, $"UPDATE journal_lines SET base_debit = base_debit + 1, debit = debit + 1 WHERE journal_entry_id = '{posted.Id}' AND debit > 0"));
        Assert.Contains("cannot be changed", update.MessageText);

        var delete = await Assert.ThrowsAsync<PostgresException>(() => Execute(connection, $"DELETE FROM journal_entries WHERE id = '{posted.Id}'"));
        Assert.Contains("cannot be changed or deleted", delete.MessageText);

        var audit = await Assert.ThrowsAsync<PostgresException>(() => Execute(connection, "DELETE FROM audit_entries"));
        Assert.Contains("append-only", audit.MessageText);
    }

    [Fact]
    public async Task Database_refuses_an_unbalanced_posted_journal_at_commit()
    {
        var books = await Create(factory);
        await using var connection = new NpgsqlConnection(factory.AdminConnectionString);
        await connection.OpenAsync();
        await using var tx = await connection.BeginTransactionAsync();

        var journalId = Guid.NewGuid();
        await Execute(connection, $"""
            INSERT INTO journal_entries (id, tenant_id, company_id, number, type, status, entry_date, period_id, description, created_by, created_at, posted_by, posted_at)
            VALUES ('{journalId}', '{books.TenantId}', '{books.CompanyId}', 'HACK-1', 'Manual', 'Posted', '2026-06-30', '{books.Period(6).Id}', 'bypass', 'x', now(), 'x', now());
            INSERT INTO journal_lines (id, tenant_id, journal_entry_id, line_number, account_id, currency_code, exchange_rate, debit, credit, base_debit, base_credit)
            VALUES ('{Guid.NewGuid()}', '{books.TenantId}', '{journalId}', 1, '{books.Rent}', 'KES', 1, 100, 0, 100, 0),
                   ('{Guid.NewGuid()}', '{books.TenantId}', '{journalId}', 2, '{books.Cash}', 'KES', 1, 0, 90, 0, 90);
            """, tx);

        var ex = await Assert.ThrowsAsync<PostgresException>(() => tx.CommitAsync());
        Assert.Contains("does not balance", ex.MessageText);
    }

    [Fact]
    public async Task Database_keeps_the_posted_mark_on_lines_in_step_with_the_journal()
    {
        var books = await Create(factory);
        var draft = await books.Maker.Post<JournalResponse>(books.Url("/journals"),
            Journal(June30, "Draft", Dr(books.Rent, 100m), Cr(books.Cash, 100m)), HttpStatusCode.Created);
        var posted = await books.Maker.Post<JournalResponse>(books.Url("/postings"), books.SystemPosting("flag-1", June30, 100m), HttpStatusCode.Created);

        await using var connection = new NpgsqlConnection(factory.AdminConnectionString);
        await connection.OpenAsync();

        // A draft's lines cannot be marked posted, or reports would count them.
        var forged = await Assert.ThrowsAsync<PostgresException>(() =>
            Execute(connection, $"UPDATE journal_lines SET is_posted = true WHERE journal_entry_id = '{draft.Id}'"));
        Assert.Contains("marked posted", forged.MessageText);

        // A posted journal's lines cannot be unmarked or moved out of results.
        foreach (var change in new[] { "is_posted = false", "is_closing = true" })
        {
            var ex = await Assert.ThrowsAsync<PostgresException>(() =>
                Execute(connection, $"UPDATE journal_lines SET {change} WHERE journal_entry_id = '{posted.Id}'"));
            Assert.Contains("cannot be changed", ex.MessageText);
        }

        var tb = await books.Maker.Get<Ecosys.Finance.Infrastructure.Reporting.TrialBalance>(books.Url("/reports/trial-balance?asOf=2026-06-30"));
        Assert.Equal(100m, tb.Rows.Where(r => r.AccountId == books.Receivables).Sum(r => r.Debit));
        Assert.DoesNotContain(tb.Rows, r => r.AccountId == books.Rent);
    }

    private static async Task Execute(NpgsqlConnection connection, string sql, NpgsqlTransaction? tx = null)
    {
        await using var command = new NpgsqlCommand(sql, connection, tx);
        await command.ExecuteNonQueryAsync();
    }
}
