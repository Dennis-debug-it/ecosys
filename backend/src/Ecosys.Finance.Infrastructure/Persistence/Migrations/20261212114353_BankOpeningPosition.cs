using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Ecosys.Finance.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class BankOpeningPosition : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<Guid>(
                name: "matched_opening_item_id",
                table: "bank_statement_lines",
                type: "uuid",
                nullable: true);

            migrationBuilder.CreateTable(
                name: "bank_opening_positions",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    tenant_id = table.Column<Guid>(type: "uuid", nullable: false),
                    company_id = table.Column<Guid>(type: "uuid", nullable: false),
                    bank_account_id = table.Column<Guid>(type: "uuid", nullable: false),
                    cut_over_date = table.Column<DateOnly>(type: "date", nullable: false),
                    statement_balance = table.Column<decimal>(type: "numeric(19,4)", precision: 19, scale: 4, nullable: false),
                    created_by = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false),
                    created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_bank_opening_positions", x => x.id);
                    table.ForeignKey(
                        name: "fk_bank_opening_positions_bank_accounts_bank_account_id",
                        column: x => x.bank_account_id,
                        principalTable: "bank_accounts",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "bank_opening_items",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    tenant_id = table.Column<Guid>(type: "uuid", nullable: false),
                    position_id = table.Column<Guid>(type: "uuid", nullable: false),
                    bank_account_id = table.Column<Guid>(type: "uuid", nullable: false),
                    line_number = table.Column<int>(type: "integer", nullable: false),
                    date = table.Column<DateOnly>(type: "date", nullable: false),
                    reference = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: true),
                    description = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: false),
                    amount = table.Column<decimal>(type: "numeric(19,4)", precision: 19, scale: 4, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_bank_opening_items", x => x.id);
                    table.ForeignKey(
                        name: "fk_bank_opening_items_bank_opening_positions_position_id",
                        column: x => x.position_id,
                        principalTable: "bank_opening_positions",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "ix_bank_statement_lines_matched_opening_item_id",
                table: "bank_statement_lines",
                column: "matched_opening_item_id");

            migrationBuilder.CreateIndex(
                name: "ix_bank_statement_lines_tenant_id_matched_opening_item_id",
                table: "bank_statement_lines",
                columns: new[] { "tenant_id", "matched_opening_item_id" },
                unique: true,
                filter: "matched_opening_item_id IS NOT NULL");

            migrationBuilder.AddCheckConstraint(
                name: "ck_bank_statement_lines_one_match",
                table: "bank_statement_lines",
                sql: "matched_journal_line_id IS NULL OR matched_opening_item_id IS NULL");

            migrationBuilder.CreateIndex(
                name: "ix_bank_opening_items_position_id",
                table: "bank_opening_items",
                column: "position_id");

            migrationBuilder.CreateIndex(
                name: "ix_bank_opening_items_tenant_id_bank_account_id",
                table: "bank_opening_items",
                columns: new[] { "tenant_id", "bank_account_id" });

            migrationBuilder.CreateIndex(
                name: "ix_bank_opening_positions_bank_account_id",
                table: "bank_opening_positions",
                column: "bank_account_id");

            migrationBuilder.CreateIndex(
                name: "ix_bank_opening_positions_tenant_id_bank_account_id",
                table: "bank_opening_positions",
                columns: new[] { "tenant_id", "bank_account_id" },
                unique: true);

            migrationBuilder.AddForeignKey(
                name: "fk_bank_statement_lines_bank_opening_items_matched_opening_ite",
                table: "bank_statement_lines",
                column: "matched_opening_item_id",
                principalTable: "bank_opening_items",
                principalColumn: "id",
                onDelete: ReferentialAction.Restrict);

            migrationBuilder.EnableTenantIsolation("bank_opening_positions", "bank_opening_items");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropForeignKey(
                name: "fk_bank_statement_lines_bank_opening_items_matched_opening_ite",
                table: "bank_statement_lines");

            migrationBuilder.DisableTenantIsolation("bank_opening_positions", "bank_opening_items");

            migrationBuilder.DropTable(
                name: "bank_opening_items");

            migrationBuilder.DropTable(
                name: "bank_opening_positions");

            migrationBuilder.DropIndex(
                name: "ix_bank_statement_lines_matched_opening_item_id",
                table: "bank_statement_lines");

            migrationBuilder.DropIndex(
                name: "ix_bank_statement_lines_tenant_id_matched_opening_item_id",
                table: "bank_statement_lines");

            migrationBuilder.DropCheckConstraint(
                name: "ck_bank_statement_lines_one_match",
                table: "bank_statement_lines");

            migrationBuilder.DropColumn(
                name: "matched_opening_item_id",
                table: "bank_statement_lines");
        }
    }
}
