using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Ecosys.Finance.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class SubledgerClose : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "subledger",
                table: "period_status_changes",
                type: "character varying(20)",
                maxLength: 20,
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "closed_subledgers",
                table: "accounting_periods",
                type: "integer",
                nullable: false,
                defaultValue: 0);

            // A period already closed has every sub-ledger closed with it.
            migrationBuilder.Sql("""
                ALTER TABLE accounting_periods NO FORCE ROW LEVEL SECURITY;
                UPDATE accounting_periods SET closed_subledgers = 15 WHERE status = 'Closed';
                ALTER TABLE accounting_periods FORCE ROW LEVEL SECURITY;
                """);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "subledger",
                table: "period_status_changes");

            migrationBuilder.DropColumn(
                name: "closed_subledgers",
                table: "accounting_periods");
        }
    }
}
