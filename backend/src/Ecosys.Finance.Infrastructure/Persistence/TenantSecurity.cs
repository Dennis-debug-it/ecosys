using Microsoft.EntityFrameworkCore.Migrations;

namespace Ecosys.Finance.Infrastructure.Persistence;

/// <summary>
/// Row-level security and grants. Every migration that creates a tenant-owned table must call
/// <see cref="EnableTenantIsolation"/> for it; an integration test fails if one is missed.
/// </summary>
public static class TenantSecurity
{
    /// <summary>The login role the API connects as. It has no BYPASSRLS and owns no tables.</summary>
    public const string AppRole = "ecosys_finance_app";

    public static void EnableTenantIsolation(this MigrationBuilder migrationBuilder, params string[] tables)
    {
        foreach (var table in tables)
        {
            migrationBuilder.Sql($"""
                ALTER TABLE {table} ENABLE ROW LEVEL SECURITY;
                ALTER TABLE {table} FORCE ROW LEVEL SECURITY;
                CREATE POLICY tenant_isolation ON {table}
                    USING (tenant_id = NULLIF(current_setting('app.tenant_id', true), '')::uuid)
                    WITH CHECK (tenant_id = NULLIF(current_setting('app.tenant_id', true), '')::uuid);
                """);
        }
    }

    public static void DisableTenantIsolation(this MigrationBuilder migrationBuilder, params string[] tables)
    {
        foreach (var table in tables)
        {
            migrationBuilder.Sql($"""
                DROP POLICY IF EXISTS tenant_isolation ON {table};
                ALTER TABLE {table} NO FORCE ROW LEVEL SECURITY;
                ALTER TABLE {table} DISABLE ROW LEVEL SECURITY;
                """);
        }
    }

    /// <summary>
    /// Grants the app role data access to every table, now and (through default privileges) in future
    /// migrations run by the same owner. Append-only tables get no UPDATE or DELETE. Skipped when the
    /// role does not exist, so a deployment can create it later and rerun this grant.
    /// </summary>
    public static void GrantAppRole(this MigrationBuilder migrationBuilder, params string[] appendOnlyTables)
    {
        var revokes = string.Join("\n", appendOnlyTables.Select(t => $"        REVOKE UPDATE, DELETE, TRUNCATE ON {t} FROM {AppRole};"));
        migrationBuilder.Sql($"""
            DO $$
            BEGIN
                IF EXISTS (SELECT 1 FROM pg_roles WHERE rolname = '{AppRole}') THEN
                    GRANT USAGE ON SCHEMA public TO {AppRole};
                    GRANT SELECT, INSERT, UPDATE, DELETE ON ALL TABLES IN SCHEMA public TO {AppRole};
                    GRANT USAGE, SELECT ON ALL SEQUENCES IN SCHEMA public TO {AppRole};
                    ALTER DEFAULT PRIVILEGES IN SCHEMA public GRANT SELECT, INSERT, UPDATE, DELETE ON TABLES TO {AppRole};
                    ALTER DEFAULT PRIVILEGES IN SCHEMA public GRANT USAGE, SELECT ON SEQUENCES TO {AppRole};
                    REVOKE INSERT, UPDATE, DELETE ON __ef_migrations_history FROM {AppRole};
            {revokes}
                END IF;
            END $$;
            """);
    }
}
