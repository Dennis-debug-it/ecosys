using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Ecosys.Finance.Infrastructure.Persistence.Migrations
{
    /// <summary>Database-enforced tenant isolation for every tenant-owned table, and app role grants.</summary>
    public partial class TenantRowLevelSecurity : Migration
    {
        private static readonly string[] Tables =
        [
            "companies", "branches", "exchange_rates", "accounts", "fiscal_years", "accounting_periods",
            "period_status_changes", "number_series", "journal_entries", "journal_lines", "audit_entries",
        ];

        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.EnableTenantIsolation(Tables);
            migrationBuilder.GrantAppRole("audit_entries", "period_status_changes");
        }

        protected override void Down(MigrationBuilder migrationBuilder) =>
            migrationBuilder.DisableTenantIsolation(Tables);
    }
}
