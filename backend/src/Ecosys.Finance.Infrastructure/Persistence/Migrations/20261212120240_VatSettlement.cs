using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Ecosys.Finance.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class VatSettlement : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "vat_settlements",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    tenant_id = table.Column<Guid>(type: "uuid", nullable: false),
                    company_id = table.Column<Guid>(type: "uuid", nullable: false),
                    period_from = table.Column<DateOnly>(type: "date", nullable: false),
                    period_to = table.Column<DateOnly>(type: "date", nullable: false),
                    date = table.Column<DateOnly>(type: "date", nullable: false),
                    output_vat = table.Column<decimal>(type: "numeric(19,4)", precision: 19, scale: 4, nullable: false),
                    input_vat = table.Column<decimal>(type: "numeric(19,4)", precision: 19, scale: 4, nullable: false),
                    withholding_vat_credits = table.Column<decimal>(type: "numeric(19,4)", precision: 19, scale: 4, nullable: false),
                    net_vat_payable = table.Column<decimal>(type: "numeric(19,4)", precision: 19, scale: 4, nullable: false),
                    payable_account_id = table.Column<Guid>(type: "uuid", nullable: false),
                    journal_id = table.Column<Guid>(type: "uuid", nullable: true),
                    reversal_journal_id = table.Column<Guid>(type: "uuid", nullable: true),
                    reversal_reason = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: true),
                    settled_by = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false),
                    settled_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_vat_settlements", x => x.id);
                    table.CheckConstraint("ck_vat_settlements_period", "period_from <= period_to AND date >= period_to");
                    table.ForeignKey(
                        name: "fk_vat_settlements_accounts_payable_account_id",
                        column: x => x.payable_account_id,
                        principalTable: "accounts",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_vat_settlements_companies_company_id",
                        column: x => x.company_id,
                        principalTable: "companies",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_vat_settlements_journal_entries_journal_id",
                        column: x => x.journal_id,
                        principalTable: "journal_entries",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_vat_settlements_journal_entries_reversal_journal_id",
                        column: x => x.reversal_journal_id,
                        principalTable: "journal_entries",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateIndex(
                name: "ix_vat_settlements_company_id",
                table: "vat_settlements",
                column: "company_id");

            migrationBuilder.CreateIndex(
                name: "ix_vat_settlements_journal_id",
                table: "vat_settlements",
                column: "journal_id",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ix_vat_settlements_payable_account_id",
                table: "vat_settlements",
                column: "payable_account_id");

            migrationBuilder.CreateIndex(
                name: "ix_vat_settlements_reversal_journal_id",
                table: "vat_settlements",
                column: "reversal_journal_id");

            migrationBuilder.CreateIndex(
                name: "ux_vat_settlements_live_period",
                table: "vat_settlements",
                columns: new[] { "tenant_id", "company_id", "period_from" },
                unique: true,
                filter: "reversal_journal_id IS NULL");

            migrationBuilder.EnableTenantIsolation("vat_settlements");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DisableTenantIsolation("vat_settlements");

            migrationBuilder.DropTable(
                name: "vat_settlements");
        }
    }
}
