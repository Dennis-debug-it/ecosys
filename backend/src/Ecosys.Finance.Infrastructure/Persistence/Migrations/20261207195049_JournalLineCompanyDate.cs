using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Ecosys.Finance.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class JournalLineCompanyDate : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "ix_journal_lines_tenant_id_account_id",
                table: "journal_lines");

            migrationBuilder.AddColumn<Guid>(
                name: "company_id",
                table: "journal_lines",
                type: "uuid",
                nullable: false,
                defaultValue: new Guid("00000000-0000-0000-0000-000000000000"));

            migrationBuilder.AddColumn<DateOnly>(
                name: "entry_date",
                table: "journal_lines",
                type: "date",
                nullable: false,
                defaultValue: new DateOnly(1, 1, 1));

            // Copy each journal's company and date onto its lines. Posted lines are otherwise immutable, so the trigger
            // that guards them is lifted for this one statement, which changes only the two new columns.
            migrationBuilder.Sql("""
                ALTER TABLE journal_lines DISABLE TRIGGER trg_journal_lines_immutable;
                ALTER TABLE journal_lines NO FORCE ROW LEVEL SECURITY;
                ALTER TABLE journal_entries NO FORCE ROW LEVEL SECURITY;
                UPDATE journal_lines l SET company_id = j.company_id, entry_date = j.entry_date
                FROM journal_entries j WHERE j.id = l.journal_entry_id;
                ALTER TABLE journal_entries FORCE ROW LEVEL SECURITY;
                ALTER TABLE journal_lines FORCE ROW LEVEL SECURITY;
                ALTER TABLE journal_lines ENABLE TRIGGER trg_journal_lines_immutable;
                """);

            migrationBuilder.CreateIndex(
                name: "ix_journal_lines_tenant_id_account_id_entry_date",
                table: "journal_lines",
                columns: new[] { "tenant_id", "account_id", "entry_date" });

            migrationBuilder.CreateIndex(
                name: "ix_journal_lines_tenant_id_company_id_entry_date",
                table: "journal_lines",
                columns: new[] { "tenant_id", "company_id", "entry_date" })
                .Annotation("Npgsql:IndexInclude", new[] { "account_id", "journal_entry_id", "base_debit", "base_credit" });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "ix_journal_lines_tenant_id_account_id_entry_date",
                table: "journal_lines");

            migrationBuilder.DropIndex(
                name: "ix_journal_lines_tenant_id_company_id_entry_date",
                table: "journal_lines");

            migrationBuilder.DropColumn(
                name: "company_id",
                table: "journal_lines");

            migrationBuilder.DropColumn(
                name: "entry_date",
                table: "journal_lines");

            migrationBuilder.CreateIndex(
                name: "ix_journal_lines_tenant_id_account_id",
                table: "journal_lines",
                columns: new[] { "tenant_id", "account_id" });
        }
    }
}
