using Ecosys.Finance.Infrastructure.Persistence;
using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Ecosys.Finance.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class DimensionsAndBudgets : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<Guid>(
                name: "cost_centre_id",
                table: "trade_document_lines",
                type: "uuid",
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "department_id",
                table: "trade_document_lines",
                type: "uuid",
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "project_id",
                table: "trade_document_lines",
                type: "uuid",
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "cost_centre_id",
                table: "journal_lines",
                type: "uuid",
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "department_id",
                table: "journal_lines",
                type: "uuid",
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "project_id",
                table: "journal_lines",
                type: "uuid",
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "cost_centre_id",
                table: "cashbook_lines",
                type: "uuid",
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "department_id",
                table: "cashbook_lines",
                type: "uuid",
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "project_id",
                table: "cashbook_lines",
                type: "uuid",
                nullable: true);

            migrationBuilder.CreateTable(
                name: "budgets",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    tenant_id = table.Column<Guid>(type: "uuid", nullable: false),
                    company_id = table.Column<Guid>(type: "uuid", nullable: false),
                    fiscal_year_id = table.Column<Guid>(type: "uuid", nullable: false),
                    kind = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                    name = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                    revision = table.Column<int>(type: "integer", nullable: false),
                    revision_of = table.Column<Guid>(type: "uuid", nullable: true),
                    period_count = table.Column<int>(type: "integer", nullable: false),
                    notes = table.Column<string>(type: "character varying(2000)", maxLength: 2000, nullable: true),
                    status = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                    lines = table.Column<string>(type: "jsonb", nullable: false),
                    actuals_through = table.Column<DateOnly>(type: "date", nullable: true),
                    created_by = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false),
                    created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    submitted_by = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: true),
                    submitted_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    approved_by = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: true),
                    approved_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    return_reason = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: true),
                    superseded_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    xmin = table.Column<uint>(type: "xid", rowVersion: true, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_budgets", x => x.id);
                    table.ForeignKey(
                        name: "fk_budgets_budgets_revision_of",
                        column: x => x.revision_of,
                        principalTable: "budgets",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_budgets_companies_company_id",
                        column: x => x.company_id,
                        principalTable: "companies",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_budgets_fiscal_years_fiscal_year_id",
                        column: x => x.fiscal_year_id,
                        principalTable: "fiscal_years",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "dimension_rules",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    tenant_id = table.Column<Guid>(type: "uuid", nullable: false),
                    company_id = table.Column<Guid>(type: "uuid", nullable: false),
                    account_id = table.Column<Guid>(type: "uuid", nullable: false),
                    type = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_dimension_rules", x => x.id);
                    table.ForeignKey(
                        name: "fk_dimension_rules_accounts_account_id",
                        column: x => x.account_id,
                        principalTable: "accounts",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "fk_dimension_rules_companies_company_id",
                        column: x => x.company_id,
                        principalTable: "companies",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "dimensions",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    tenant_id = table.Column<Guid>(type: "uuid", nullable: false),
                    company_id = table.Column<Guid>(type: "uuid", nullable: false),
                    type = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                    code = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                    name = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                    parent_id = table.Column<Guid>(type: "uuid", nullable: true),
                    manager_user_id = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: true),
                    is_active = table.Column<bool>(type: "boolean", nullable: false),
                    customer_id = table.Column<Guid>(type: "uuid", nullable: true),
                    start_date = table.Column<DateOnly>(type: "date", nullable: true),
                    end_date = table.Column<DateOnly>(type: "date", nullable: true),
                    contract_value = table.Column<decimal>(type: "numeric(19,4)", precision: 19, scale: 4, nullable: true),
                    project_status = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: true),
                    xmin = table.Column<uint>(type: "xid", rowVersion: true, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_dimensions", x => x.id);
                    table.ForeignKey(
                        name: "fk_dimensions_companies_company_id",
                        column: x => x.company_id,
                        principalTable: "companies",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_dimensions_dimensions_parent_id",
                        column: x => x.parent_id,
                        principalTable: "dimensions",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_dimensions_parties_customer_id",
                        column: x => x.customer_id,
                        principalTable: "parties",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateIndex(
                name: "ix_trade_document_lines_cost_centre_id",
                table: "trade_document_lines",
                column: "cost_centre_id");

            migrationBuilder.CreateIndex(
                name: "ix_trade_document_lines_department_id",
                table: "trade_document_lines",
                column: "department_id");

            migrationBuilder.CreateIndex(
                name: "ix_trade_document_lines_project_id",
                table: "trade_document_lines",
                column: "project_id");

            migrationBuilder.CreateIndex(
                name: "ix_journal_lines_cost_centre_id",
                table: "journal_lines",
                column: "cost_centre_id");

            migrationBuilder.CreateIndex(
                name: "ix_journal_lines_department_id",
                table: "journal_lines",
                column: "department_id");

            migrationBuilder.CreateIndex(
                name: "ix_journal_lines_project_id",
                table: "journal_lines",
                column: "project_id");

            migrationBuilder.CreateIndex(
                name: "ix_journal_lines_tenant_id_cost_centre_id",
                table: "journal_lines",
                columns: new[] { "tenant_id", "cost_centre_id" },
                filter: "cost_centre_id IS NOT NULL");

            migrationBuilder.CreateIndex(
                name: "ix_journal_lines_tenant_id_project_id",
                table: "journal_lines",
                columns: new[] { "tenant_id", "project_id" },
                filter: "project_id IS NOT NULL");

            migrationBuilder.CreateIndex(
                name: "ix_cashbook_lines_cost_centre_id",
                table: "cashbook_lines",
                column: "cost_centre_id");

            migrationBuilder.CreateIndex(
                name: "ix_cashbook_lines_department_id",
                table: "cashbook_lines",
                column: "department_id");

            migrationBuilder.CreateIndex(
                name: "ix_cashbook_lines_project_id",
                table: "cashbook_lines",
                column: "project_id");

            migrationBuilder.CreateIndex(
                name: "ix_budgets_company_id_fiscal_year_id_kind",
                table: "budgets",
                columns: new[] { "company_id", "fiscal_year_id", "kind" });

            migrationBuilder.CreateIndex(
                name: "ix_budgets_fiscal_year_id",
                table: "budgets",
                column: "fiscal_year_id");

            migrationBuilder.CreateIndex(
                name: "ix_budgets_one_approved",
                table: "budgets",
                columns: new[] { "company_id", "fiscal_year_id", "kind", "name" },
                unique: true,
                filter: "status = 'Approved'");

            migrationBuilder.CreateIndex(
                name: "ix_budgets_revision_of",
                table: "budgets",
                column: "revision_of");

            migrationBuilder.CreateIndex(
                name: "ix_dimension_rules_account_id",
                table: "dimension_rules",
                column: "account_id");

            migrationBuilder.CreateIndex(
                name: "ix_dimension_rules_company_id_account_id_type",
                table: "dimension_rules",
                columns: new[] { "company_id", "account_id", "type" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ix_dimensions_company_id_type_code",
                table: "dimensions",
                columns: new[] { "company_id", "type", "code" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ix_dimensions_customer_id",
                table: "dimensions",
                column: "customer_id");

            migrationBuilder.CreateIndex(
                name: "ix_dimensions_parent_id",
                table: "dimensions",
                column: "parent_id");

            migrationBuilder.AddForeignKey(
                name: "fk_cashbook_lines_dimensions_cost_centre_id",
                table: "cashbook_lines",
                column: "cost_centre_id",
                principalTable: "dimensions",
                principalColumn: "id",
                onDelete: ReferentialAction.Restrict);

            migrationBuilder.AddForeignKey(
                name: "fk_cashbook_lines_dimensions_department_id",
                table: "cashbook_lines",
                column: "department_id",
                principalTable: "dimensions",
                principalColumn: "id",
                onDelete: ReferentialAction.Restrict);

            migrationBuilder.AddForeignKey(
                name: "fk_cashbook_lines_dimensions_project_id",
                table: "cashbook_lines",
                column: "project_id",
                principalTable: "dimensions",
                principalColumn: "id",
                onDelete: ReferentialAction.Restrict);

            migrationBuilder.AddForeignKey(
                name: "fk_journal_lines_dimensions_cost_centre_id",
                table: "journal_lines",
                column: "cost_centre_id",
                principalTable: "dimensions",
                principalColumn: "id",
                onDelete: ReferentialAction.Restrict);

            migrationBuilder.AddForeignKey(
                name: "fk_journal_lines_dimensions_department_id",
                table: "journal_lines",
                column: "department_id",
                principalTable: "dimensions",
                principalColumn: "id",
                onDelete: ReferentialAction.Restrict);

            migrationBuilder.AddForeignKey(
                name: "fk_journal_lines_dimensions_project_id",
                table: "journal_lines",
                column: "project_id",
                principalTable: "dimensions",
                principalColumn: "id",
                onDelete: ReferentialAction.Restrict);

            migrationBuilder.AddForeignKey(
                name: "fk_trade_document_lines_dimensions_cost_centre_id",
                table: "trade_document_lines",
                column: "cost_centre_id",
                principalTable: "dimensions",
                principalColumn: "id",
                onDelete: ReferentialAction.Restrict);

            migrationBuilder.AddForeignKey(
                name: "fk_trade_document_lines_dimensions_department_id",
                table: "trade_document_lines",
                column: "department_id",
                principalTable: "dimensions",
                principalColumn: "id",
                onDelete: ReferentialAction.Restrict);

            migrationBuilder.AddForeignKey(
                name: "fk_trade_document_lines_dimensions_project_id",
                table: "trade_document_lines",
                column: "project_id",
                principalTable: "dimensions",
                principalColumn: "id",
                onDelete: ReferentialAction.Restrict);

            migrationBuilder.EnableTenantIsolation("dimensions", "dimension_rules", "budgets");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DisableTenantIsolation("dimensions", "dimension_rules", "budgets");

            migrationBuilder.DropForeignKey(
                name: "fk_cashbook_lines_dimensions_cost_centre_id",
                table: "cashbook_lines");

            migrationBuilder.DropForeignKey(
                name: "fk_cashbook_lines_dimensions_department_id",
                table: "cashbook_lines");

            migrationBuilder.DropForeignKey(
                name: "fk_cashbook_lines_dimensions_project_id",
                table: "cashbook_lines");

            migrationBuilder.DropForeignKey(
                name: "fk_journal_lines_dimensions_cost_centre_id",
                table: "journal_lines");

            migrationBuilder.DropForeignKey(
                name: "fk_journal_lines_dimensions_department_id",
                table: "journal_lines");

            migrationBuilder.DropForeignKey(
                name: "fk_journal_lines_dimensions_project_id",
                table: "journal_lines");

            migrationBuilder.DropForeignKey(
                name: "fk_trade_document_lines_dimensions_cost_centre_id",
                table: "trade_document_lines");

            migrationBuilder.DropForeignKey(
                name: "fk_trade_document_lines_dimensions_department_id",
                table: "trade_document_lines");

            migrationBuilder.DropForeignKey(
                name: "fk_trade_document_lines_dimensions_project_id",
                table: "trade_document_lines");

            migrationBuilder.DropTable(
                name: "budgets");

            migrationBuilder.DropTable(
                name: "dimension_rules");

            migrationBuilder.DropTable(
                name: "dimensions");

            migrationBuilder.DropIndex(
                name: "ix_trade_document_lines_cost_centre_id",
                table: "trade_document_lines");

            migrationBuilder.DropIndex(
                name: "ix_trade_document_lines_department_id",
                table: "trade_document_lines");

            migrationBuilder.DropIndex(
                name: "ix_trade_document_lines_project_id",
                table: "trade_document_lines");

            migrationBuilder.DropIndex(
                name: "ix_journal_lines_cost_centre_id",
                table: "journal_lines");

            migrationBuilder.DropIndex(
                name: "ix_journal_lines_department_id",
                table: "journal_lines");

            migrationBuilder.DropIndex(
                name: "ix_journal_lines_project_id",
                table: "journal_lines");

            migrationBuilder.DropIndex(
                name: "ix_journal_lines_tenant_id_cost_centre_id",
                table: "journal_lines");

            migrationBuilder.DropIndex(
                name: "ix_journal_lines_tenant_id_project_id",
                table: "journal_lines");

            migrationBuilder.DropIndex(
                name: "ix_cashbook_lines_cost_centre_id",
                table: "cashbook_lines");

            migrationBuilder.DropIndex(
                name: "ix_cashbook_lines_department_id",
                table: "cashbook_lines");

            migrationBuilder.DropIndex(
                name: "ix_cashbook_lines_project_id",
                table: "cashbook_lines");

            migrationBuilder.DropColumn(
                name: "cost_centre_id",
                table: "trade_document_lines");

            migrationBuilder.DropColumn(
                name: "department_id",
                table: "trade_document_lines");

            migrationBuilder.DropColumn(
                name: "project_id",
                table: "trade_document_lines");

            migrationBuilder.DropColumn(
                name: "cost_centre_id",
                table: "journal_lines");

            migrationBuilder.DropColumn(
                name: "department_id",
                table: "journal_lines");

            migrationBuilder.DropColumn(
                name: "project_id",
                table: "journal_lines");

            migrationBuilder.DropColumn(
                name: "cost_centre_id",
                table: "cashbook_lines");

            migrationBuilder.DropColumn(
                name: "department_id",
                table: "cashbook_lines");

            migrationBuilder.DropColumn(
                name: "project_id",
                table: "cashbook_lines");
        }
    }
}
