using System.Net;
using Ecosys.Finance.Api.Contracts;
using Npgsql;
using static Ecosys.Finance.IntegrationTests.Books;

namespace Ecosys.Finance.IntegrationTests;

/// <summary>Tenant isolation enforced by PostgreSQL itself, for the role the API connects as.</summary>
public sealed class RowLevelSecurityTests(FinanceApiFactory factory) : IClassFixture<FinanceApiFactory>
{
    [Fact]
    public async Task App_role_sees_only_the_tenant_set_on_its_connection()
    {
        var books = await Create(factory);
        await books.Maker.Post<JournalResponse>(books.Url("/postings"), books.SystemPosting("rls-1", new DateOnly(2026, 5, 5), 10m), HttpStatusCode.Created);

        await using var connection = await OpenAsAppAsync(tenant: null);
        Assert.Equal(0L, await CountAsync(connection, "journal_entries"));
        Assert.Equal(0L, await CountAsync(connection, "companies"));

        await SetTenantAsync(connection, Guid.NewGuid());
        Assert.Equal(0L, await CountAsync(connection, "journal_entries"));

        await SetTenantAsync(connection, books.TenantId);
        Assert.Equal(1L, await CountAsync(connection, "journal_entries"));
        Assert.Equal(1L, await CountAsync(connection, "companies"));
    }

    [Fact]
    public async Task App_role_cannot_write_rows_for_another_tenant()
    {
        var books = await Create(factory);
        await using var connection = await OpenAsAppAsync(Guid.NewGuid());

        var ex = await Assert.ThrowsAsync<PostgresException>(async () =>
        {
            await using var command = new NpgsqlCommand($"""
                INSERT INTO branches (id, tenant_id, company_id, code, name, is_active)
                VALUES ('{Guid.NewGuid()}', '{books.TenantId}', '{books.CompanyId}', 'X', 'Intruder', true)
                """, connection);
            await command.ExecuteNonQueryAsync();
        });
        Assert.Equal(PostgresErrorCodes.InsufficientPrivilege, ex.SqlState);
    }

    [Fact]
    public async Task App_role_cannot_rewrite_the_audit_trail()
    {
        var books = await Create(factory);
        await using var connection = await OpenAsAppAsync(books.TenantId);

        var ex = await Assert.ThrowsAsync<PostgresException>(async () =>
        {
            await using var command = new NpgsqlCommand("UPDATE audit_entries SET user_id = 'someone-else'", connection);
            await command.ExecuteNonQueryAsync();
        });
        Assert.Equal(PostgresErrorCodes.InsufficientPrivilege, ex.SqlState);
    }

    /// <summary>
    /// Guards future migrations: every table with a tenant_id column must have forced row-level security.
    /// Two exceptions hold no financial data: the M-Pesa routing table, read before the tenant is known, and the
    /// background-job roster, which lists the tenants a job must visit.
    /// </summary>
    [Fact]
    public async Task Every_tenant_table_has_forced_row_level_security()
    {
        await Create(factory);
        await using var connection = new NpgsqlConnection(factory.AdminConnectionString);
        await connection.OpenAsync();
        await using var command = new NpgsqlCommand("""
            SELECT c.relname
            FROM pg_class c
            JOIN pg_namespace n ON n.oid = c.relnamespace AND n.nspname = 'public'
            WHERE c.relkind = 'r' AND c.relname NOT IN ('mpesa_endpoints', 'job_tenants')
              AND EXISTS (SELECT 1 FROM pg_attribute a WHERE a.attrelid = c.oid AND a.attname = 'tenant_id' AND NOT a.attisdropped)
              AND NOT (c.relrowsecurity AND c.relforcerowsecurity
                       AND EXISTS (SELECT 1 FROM pg_policy p WHERE p.polrelid = c.oid))
            """, connection);
        var unprotected = new List<string>();
        await using (var reader = await command.ExecuteReaderAsync())
            while (await reader.ReadAsync()) unprotected.Add(reader.GetString(0));

        Assert.Empty(unprotected);
    }

    private async Task<NpgsqlConnection> OpenAsAppAsync(Guid? tenant)
    {
        var connection = new NpgsqlConnection(factory.ConnectionString);
        await connection.OpenAsync();
        if (tenant is { } id) await SetTenantAsync(connection, id);
        return connection;
    }

    private static async Task SetTenantAsync(NpgsqlConnection connection, Guid tenant)
    {
        await using var command = new NpgsqlCommand($"SELECT set_config('app.tenant_id', '{tenant}', false)", connection);
        await command.ExecuteNonQueryAsync();
    }

    private static async Task<long> CountAsync(NpgsqlConnection connection, string table)
    {
        await using var command = new NpgsqlCommand($"SELECT count(*) FROM {table}", connection);
        return (long)(await command.ExecuteScalarAsync())!;
    }
}
