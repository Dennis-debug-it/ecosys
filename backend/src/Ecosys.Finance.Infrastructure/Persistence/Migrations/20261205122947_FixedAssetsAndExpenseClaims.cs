using Ecosys.Finance.Infrastructure.Persistence;
using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Ecosys.Finance.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class FixedAssetsAndExpenseClaims : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "asset_categories",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    tenant_id = table.Column<Guid>(type: "uuid", nullable: false),
                    company_id = table.Column<Guid>(type: "uuid", nullable: false),
                    code = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                    name = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                    cost_account_id = table.Column<Guid>(type: "uuid", nullable: false),
                    accumulated_depreciation_account_id = table.Column<Guid>(type: "uuid", nullable: false),
                    depreciation_expense_account_id = table.Column<Guid>(type: "uuid", nullable: false),
                    disposal_account_id = table.Column<Guid>(type: "uuid", nullable: false),
                    impairment_account_id = table.Column<Guid>(type: "uuid", nullable: false),
                    revaluation_surplus_account_id = table.Column<Guid>(type: "uuid", nullable: true),
                    method = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                    useful_life_months = table.Column<int>(type: "integer", nullable: false),
                    reducing_rate_percent = table.Column<decimal>(type: "numeric(7,4)", precision: 7, scale: 4, nullable: false),
                    residual_percent = table.Column<decimal>(type: "numeric(7,4)", precision: 7, scale: 4, nullable: false),
                    tax_rate_percent = table.Column<decimal>(type: "numeric(7,4)", precision: 7, scale: 4, nullable: false),
                    tax_method = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                    is_active = table.Column<bool>(type: "boolean", nullable: false),
                    xmin = table.Column<uint>(type: "xid", rowVersion: true, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_asset_categories", x => x.id);
                    table.ForeignKey(
                        name: "fk_asset_categories_accounts_accumulated_depreciation_account_",
                        column: x => x.accumulated_depreciation_account_id,
                        principalTable: "accounts",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_asset_categories_accounts_cost_account_id",
                        column: x => x.cost_account_id,
                        principalTable: "accounts",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_asset_categories_accounts_depreciation_expense_account_id",
                        column: x => x.depreciation_expense_account_id,
                        principalTable: "accounts",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_asset_categories_accounts_disposal_account_id",
                        column: x => x.disposal_account_id,
                        principalTable: "accounts",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_asset_categories_accounts_impairment_account_id",
                        column: x => x.impairment_account_id,
                        principalTable: "accounts",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_asset_categories_accounts_revaluation_surplus_account_id",
                        column: x => x.revaluation_surplus_account_id,
                        principalTable: "accounts",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_asset_categories_companies_company_id",
                        column: x => x.company_id,
                        principalTable: "companies",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "expense_claim_settings",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    tenant_id = table.Column<Guid>(type: "uuid", nullable: false),
                    company_id = table.Column<Guid>(type: "uuid", nullable: false),
                    payable_account_id = table.Column<Guid>(type: "uuid", nullable: true),
                    receipt_required_above = table.Column<decimal>(type: "numeric(19,4)", precision: 19, scale: 4, nullable: true),
                    xmin = table.Column<uint>(type: "xid", rowVersion: true, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_expense_claim_settings", x => x.id);
                    table.ForeignKey(
                        name: "fk_expense_claim_settings_accounts_payable_account_id",
                        column: x => x.payable_account_id,
                        principalTable: "accounts",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_expense_claim_settings_companies_company_id",
                        column: x => x.company_id,
                        principalTable: "companies",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "expense_claims",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    tenant_id = table.Column<Guid>(type: "uuid", nullable: false),
                    company_id = table.Column<Guid>(type: "uuid", nullable: false),
                    number = table.Column<string>(type: "character varying(30)", maxLength: 30, nullable: true),
                    claimant_id = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false),
                    claimant_name = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                    purpose = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: false),
                    status = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                    lines = table.Column<string>(type: "jsonb", nullable: false),
                    total = table.Column<decimal>(type: "numeric(19,4)", precision: 19, scale: 4, nullable: false),
                    tax_total = table.Column<decimal>(type: "numeric(19,4)", precision: 19, scale: 4, nullable: false),
                    created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    submitted_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    manager_approved_by = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: true),
                    manager_approved_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    finance_approved_by = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: true),
                    finance_approved_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    posting_date = table.Column<DateOnly>(type: "date", nullable: true),
                    journal_entry_id = table.Column<Guid>(type: "uuid", nullable: true),
                    return_reason = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: true),
                    rejection_reason = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: true),
                    paid_on = table.Column<DateOnly>(type: "date", nullable: true),
                    payment_journal_id = table.Column<Guid>(type: "uuid", nullable: true),
                    payment_reference = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: true),
                    xmin = table.Column<uint>(type: "xid", rowVersion: true, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_expense_claims", x => x.id);
                    table.ForeignKey(
                        name: "fk_expense_claims_companies_company_id",
                        column: x => x.company_id,
                        principalTable: "companies",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_expense_claims_journal_entries_journal_entry_id",
                        column: x => x.journal_entry_id,
                        principalTable: "journal_entries",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_expense_claims_journal_entries_payment_journal_id",
                        column: x => x.payment_journal_id,
                        principalTable: "journal_entries",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "fixed_assets",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    tenant_id = table.Column<Guid>(type: "uuid", nullable: false),
                    company_id = table.Column<Guid>(type: "uuid", nullable: false),
                    number = table.Column<string>(type: "character varying(30)", maxLength: 30, nullable: true),
                    category_id = table.Column<Guid>(type: "uuid", nullable: false),
                    name = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                    description = table.Column<string>(type: "character varying(1000)", maxLength: 1000, nullable: true),
                    serial_number = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: true),
                    status = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                    acquisition_date = table.Column<DateOnly>(type: "date", nullable: false),
                    in_service_date = table.Column<DateOnly>(type: "date", nullable: false),
                    branch_id = table.Column<Guid>(type: "uuid", nullable: true),
                    cost_centre_id = table.Column<Guid>(type: "uuid", nullable: true),
                    department_id = table.Column<Guid>(type: "uuid", nullable: true),
                    project_id = table.Column<Guid>(type: "uuid", nullable: true),
                    location = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: true),
                    custodian_user_id = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: true),
                    method = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                    useful_life_months = table.Column<int>(type: "integer", nullable: false),
                    reducing_rate_percent = table.Column<decimal>(type: "numeric(7,4)", precision: 7, scale: 4, nullable: false),
                    residual_value = table.Column<decimal>(type: "numeric(19,4)", precision: 19, scale: 4, nullable: false),
                    cost = table.Column<decimal>(type: "numeric(19,4)", precision: 19, scale: 4, nullable: false),
                    accumulated_depreciation = table.Column<decimal>(type: "numeric(19,4)", precision: 19, scale: 4, nullable: false),
                    accumulated_impairment = table.Column<decimal>(type: "numeric(19,4)", precision: 19, scale: 4, nullable: false),
                    revaluation_surplus = table.Column<decimal>(type: "numeric(19,4)", precision: 19, scale: 4, nullable: false),
                    revaluation_loss_in_profit = table.Column<decimal>(type: "numeric(19,4)", precision: 19, scale: 4, nullable: false),
                    months_depreciated = table.Column<int>(type: "integer", nullable: false),
                    depreciated_through = table.Column<DateOnly>(type: "date", nullable: true),
                    tax_cost = table.Column<decimal>(type: "numeric(19,4)", precision: 19, scale: 4, nullable: false),
                    opening_tax_written_down_value = table.Column<decimal>(type: "numeric(19,4)", precision: 19, scale: 4, nullable: true),
                    opening_tax_value_date = table.Column<DateOnly>(type: "date", nullable: true),
                    disposal_date = table.Column<DateOnly>(type: "date", nullable: true),
                    disposal_proceeds = table.Column<decimal>(type: "numeric(19,4)", precision: 19, scale: 4, nullable: true),
                    disposal_gain = table.Column<decimal>(type: "numeric(19,4)", precision: 19, scale: 4, nullable: true),
                    acquisition_journal_id = table.Column<Guid>(type: "uuid", nullable: true),
                    source_document_id = table.Column<Guid>(type: "uuid", nullable: true),
                    created_by = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false),
                    created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    xmin = table.Column<uint>(type: "xid", rowVersion: true, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_fixed_assets", x => x.id);
                    table.CheckConstraint("ck_fixed_assets_amounts", "cost >= 0 AND accumulated_depreciation >= 0 AND accumulated_impairment >= 0 AND revaluation_surplus >= 0 AND residual_value >= 0");
                    table.ForeignKey(
                        name: "fk_fixed_assets_asset_categories_category_id",
                        column: x => x.category_id,
                        principalTable: "asset_categories",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_fixed_assets_branches_branch_id",
                        column: x => x.branch_id,
                        principalTable: "branches",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_fixed_assets_companies_company_id",
                        column: x => x.company_id,
                        principalTable: "companies",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_fixed_assets_dimensions_cost_centre_id",
                        column: x => x.cost_centre_id,
                        principalTable: "dimensions",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_fixed_assets_dimensions_department_id",
                        column: x => x.department_id,
                        principalTable: "dimensions",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_fixed_assets_dimensions_project_id",
                        column: x => x.project_id,
                        principalTable: "dimensions",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_fixed_assets_journal_entries_acquisition_journal_id",
                        column: x => x.acquisition_journal_id,
                        principalTable: "journal_entries",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_fixed_assets_trade_documents_source_document_id",
                        column: x => x.source_document_id,
                        principalTable: "trade_documents",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "asset_events",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    tenant_id = table.Column<Guid>(type: "uuid", nullable: false),
                    company_id = table.Column<Guid>(type: "uuid", nullable: false),
                    asset_id = table.Column<Guid>(type: "uuid", nullable: false),
                    type = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                    date = table.Column<DateOnly>(type: "date", nullable: false),
                    cost_change = table.Column<decimal>(type: "numeric(19,4)", precision: 19, scale: 4, nullable: false),
                    depreciation_change = table.Column<decimal>(type: "numeric(19,4)", precision: 19, scale: 4, nullable: false),
                    impairment_change = table.Column<decimal>(type: "numeric(19,4)", precision: 19, scale: 4, nullable: false),
                    surplus_change = table.Column<decimal>(type: "numeric(19,4)", precision: 19, scale: 4, nullable: false),
                    journal_entry_id = table.Column<Guid>(type: "uuid", nullable: true),
                    notes = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: true),
                    created_by = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false),
                    created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_asset_events", x => x.id);
                    table.ForeignKey(
                        name: "fk_asset_events_fixed_assets_asset_id",
                        column: x => x.asset_id,
                        principalTable: "fixed_assets",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_asset_events_journal_entries_journal_entry_id",
                        column: x => x.journal_entry_id,
                        principalTable: "journal_entries",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateIndex(
                name: "ix_asset_categories_accumulated_depreciation_account_id",
                table: "asset_categories",
                column: "accumulated_depreciation_account_id");

            migrationBuilder.CreateIndex(
                name: "ix_asset_categories_company_id_code",
                table: "asset_categories",
                columns: new[] { "company_id", "code" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ix_asset_categories_cost_account_id",
                table: "asset_categories",
                column: "cost_account_id");

            migrationBuilder.CreateIndex(
                name: "ix_asset_categories_depreciation_expense_account_id",
                table: "asset_categories",
                column: "depreciation_expense_account_id");

            migrationBuilder.CreateIndex(
                name: "ix_asset_categories_disposal_account_id",
                table: "asset_categories",
                column: "disposal_account_id");

            migrationBuilder.CreateIndex(
                name: "ix_asset_categories_impairment_account_id",
                table: "asset_categories",
                column: "impairment_account_id");

            migrationBuilder.CreateIndex(
                name: "ix_asset_categories_revaluation_surplus_account_id",
                table: "asset_categories",
                column: "revaluation_surplus_account_id");

            migrationBuilder.CreateIndex(
                name: "ix_asset_events_asset_id",
                table: "asset_events",
                column: "asset_id");

            migrationBuilder.CreateIndex(
                name: "ix_asset_events_company_id_date",
                table: "asset_events",
                columns: new[] { "company_id", "date" });

            migrationBuilder.CreateIndex(
                name: "ix_asset_events_journal_entry_id",
                table: "asset_events",
                column: "journal_entry_id");

            migrationBuilder.CreateIndex(
                name: "ix_expense_claim_settings_company_id",
                table: "expense_claim_settings",
                column: "company_id",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ix_expense_claim_settings_payable_account_id",
                table: "expense_claim_settings",
                column: "payable_account_id");

            migrationBuilder.CreateIndex(
                name: "ix_expense_claims_company_id_claimant_id_status",
                table: "expense_claims",
                columns: new[] { "company_id", "claimant_id", "status" });

            migrationBuilder.CreateIndex(
                name: "ix_expense_claims_company_id_number",
                table: "expense_claims",
                columns: new[] { "company_id", "number" },
                unique: true,
                filter: "number IS NOT NULL");

            migrationBuilder.CreateIndex(
                name: "ix_expense_claims_company_id_status_posting_date",
                table: "expense_claims",
                columns: new[] { "company_id", "status", "posting_date" });

            migrationBuilder.CreateIndex(
                name: "ix_expense_claims_journal_entry_id",
                table: "expense_claims",
                column: "journal_entry_id");

            migrationBuilder.CreateIndex(
                name: "ix_expense_claims_payment_journal_id",
                table: "expense_claims",
                column: "payment_journal_id");

            migrationBuilder.CreateIndex(
                name: "ix_fixed_assets_acquisition_journal_id",
                table: "fixed_assets",
                column: "acquisition_journal_id");

            migrationBuilder.CreateIndex(
                name: "ix_fixed_assets_branch_id",
                table: "fixed_assets",
                column: "branch_id");

            migrationBuilder.CreateIndex(
                name: "ix_fixed_assets_category_id",
                table: "fixed_assets",
                column: "category_id");

            migrationBuilder.CreateIndex(
                name: "ix_fixed_assets_company_id_number",
                table: "fixed_assets",
                columns: new[] { "company_id", "number" },
                unique: true,
                filter: "number IS NOT NULL");

            migrationBuilder.CreateIndex(
                name: "ix_fixed_assets_company_id_status_category_id",
                table: "fixed_assets",
                columns: new[] { "company_id", "status", "category_id" });

            migrationBuilder.CreateIndex(
                name: "ix_fixed_assets_cost_centre_id",
                table: "fixed_assets",
                column: "cost_centre_id");

            migrationBuilder.CreateIndex(
                name: "ix_fixed_assets_department_id",
                table: "fixed_assets",
                column: "department_id");

            migrationBuilder.CreateIndex(
                name: "ix_fixed_assets_project_id",
                table: "fixed_assets",
                column: "project_id");

            migrationBuilder.CreateIndex(
                name: "ix_fixed_assets_source_document_id",
                table: "fixed_assets",
                column: "source_document_id");

            migrationBuilder.EnableTenantIsolation("asset_categories", "fixed_assets", "asset_events", "expense_claims", "expense_claim_settings");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DisableTenantIsolation("asset_categories", "fixed_assets", "asset_events", "expense_claims", "expense_claim_settings");

            migrationBuilder.DropTable(
                name: "asset_events");

            migrationBuilder.DropTable(
                name: "expense_claim_settings");

            migrationBuilder.DropTable(
                name: "expense_claims");

            migrationBuilder.DropTable(
                name: "fixed_assets");

            migrationBuilder.DropTable(
                name: "asset_categories");
        }
    }
}
