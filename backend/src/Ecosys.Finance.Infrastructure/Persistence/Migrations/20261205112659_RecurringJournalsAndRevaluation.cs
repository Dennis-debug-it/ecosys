using Ecosys.Finance.Infrastructure.Persistence;
using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Ecosys.Finance.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class RecurringJournalsAndRevaluation : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropCheckConstraint(
                name: "ck_journal_lines_one_side",
                table: "journal_lines");

            migrationBuilder.AddColumn<bool>(
                name: "is_base_only",
                table: "journal_lines",
                type: "boolean",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<DateOnly>(
                name: "auto_reverse_on",
                table: "journal_entries",
                type: "date",
                nullable: true);

            migrationBuilder.CreateTable(
                name: "recurring_journals",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    tenant_id = table.Column<Guid>(type: "uuid", nullable: false),
                    company_id = table.Column<Guid>(type: "uuid", nullable: false),
                    name = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false),
                    description = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: false),
                    reference = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: true),
                    frequency = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                    interval = table.Column<int>(type: "integer", nullable: false),
                    start_date = table.Column<DateOnly>(type: "date", nullable: false),
                    end_date = table.Column<DateOnly>(type: "date", nullable: true),
                    occurrences = table.Column<int>(type: "integer", nullable: true),
                    status = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                    posted_count = table.Column<int>(type: "integer", nullable: false),
                    next_run_date = table.Column<DateOnly>(type: "date", nullable: true),
                    lines = table.Column<string>(type: "jsonb", nullable: false),
                    created_by = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false),
                    created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    approved_by = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: true),
                    approved_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    last_run_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    last_error = table.Column<string>(type: "character varying(1000)", maxLength: 1000, nullable: true),
                    xmin = table.Column<uint>(type: "xid", rowVersion: true, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_recurring_journals", x => x.id);
                    table.ForeignKey(
                        name: "fk_recurring_journals_companies_company_id",
                        column: x => x.company_id,
                        principalTable: "companies",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.AddCheckConstraint(
                name: "ck_journal_lines_one_side",
                table: "journal_lines",
                sql: "debit >= 0 AND credit >= 0 AND base_debit >= 0 AND base_credit >= 0 AND ((NOT is_base_only AND ((debit > 0 AND credit = 0 AND base_debit > 0 AND base_credit = 0) OR (credit > 0 AND debit = 0 AND base_credit > 0 AND base_debit = 0))) OR (is_base_only AND debit = 0 AND credit = 0 AND ((base_debit > 0 AND base_credit = 0) OR (base_credit > 0 AND base_debit = 0))))");

            migrationBuilder.CreateIndex(
                name: "ix_recurring_journals_company_id",
                table: "recurring_journals",
                column: "company_id");

            migrationBuilder.CreateIndex(
                name: "ix_recurring_journals_status_next_run_date",
                table: "recurring_journals",
                columns: new[] { "status", "next_run_date" });

            migrationBuilder.CreateIndex(
                name: "ix_recurring_journals_tenant_id_company_id_name",
                table: "recurring_journals",
                columns: new[] { "tenant_id", "company_id", "name" },
                unique: true);

            migrationBuilder.EnableTenantIsolation("recurring_journals");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DisableTenantIsolation("recurring_journals");

            migrationBuilder.DropTable(
                name: "recurring_journals");

            migrationBuilder.DropCheckConstraint(
                name: "ck_journal_lines_one_side",
                table: "journal_lines");

            migrationBuilder.DropColumn(
                name: "is_base_only",
                table: "journal_lines");

            migrationBuilder.DropColumn(
                name: "auto_reverse_on",
                table: "journal_entries");

            migrationBuilder.AddCheckConstraint(
                name: "ck_journal_lines_one_side",
                table: "journal_lines",
                sql: "debit >= 0 AND credit >= 0 AND base_debit >= 0 AND base_credit >= 0 AND ((debit > 0 AND credit = 0 AND base_debit > 0 AND base_credit = 0) OR (credit > 0 AND debit = 0 AND base_credit > 0 AND base_debit = 0))");
        }
    }
}
