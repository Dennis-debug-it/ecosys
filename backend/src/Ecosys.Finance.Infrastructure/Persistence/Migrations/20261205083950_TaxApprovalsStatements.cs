using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Ecosys.Finance.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class TaxApprovalsStatements : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<Guid>(
                name: "closing_journal_id",
                table: "fiscal_years",
                type: "uuid",
                nullable: true);

            migrationBuilder.AddColumn<bool>(
                name: "is_closed",
                table: "fiscal_years",
                type: "boolean",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<Guid>(
                name: "exchange_gain_loss_account_id",
                table: "companies",
                type: "uuid",
                nullable: true);

            migrationBuilder.AddColumn<bool>(
                name: "is_withholding_vat_agent",
                table: "companies",
                type: "boolean",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<Guid>(
                name: "payables_account_id",
                table: "companies",
                type: "uuid",
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "receivables_account_id",
                table: "companies",
                type: "uuid",
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "retained_earnings_account_id",
                table: "companies",
                type: "uuid",
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "suspense_account_id",
                table: "companies",
                type: "uuid",
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "withholding_vat_tax_code_id",
                table: "companies",
                type: "uuid",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "category",
                table: "accounts",
                type: "character varying(40)",
                maxLength: 40,
                nullable: false,
                defaultValue: "");

            migrationBuilder.CreateTable(
                name: "approval_limits",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    tenant_id = table.Column<Guid>(type: "uuid", nullable: false),
                    company_id = table.Column<Guid>(type: "uuid", nullable: false),
                    user_id = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false),
                    document_type = table.Column<string>(type: "character varying(30)", maxLength: 30, nullable: false),
                    max_amount = table.Column<decimal>(type: "numeric(19,4)", precision: 19, scale: 4, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_approval_limits", x => x.id);
                    table.ForeignKey(
                        name: "fk_approval_limits_companies_company_id",
                        column: x => x.company_id,
                        principalTable: "companies",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "tax_codes",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    tenant_id = table.Column<Guid>(type: "uuid", nullable: false),
                    company_id = table.Column<Guid>(type: "uuid", nullable: false),
                    code = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                    name = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false),
                    kind = table.Column<string>(type: "character varying(30)", maxLength: 30, nullable: false),
                    vat_treatment = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: true),
                    sales_account_id = table.Column<Guid>(type: "uuid", nullable: true),
                    purchase_account_id = table.Column<Guid>(type: "uuid", nullable: true),
                    etims_tax_type = table.Column<string>(type: "character varying(5)", maxLength: 5, nullable: true),
                    is_active = table.Column<bool>(type: "boolean", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_tax_codes", x => x.id);
                    table.ForeignKey(
                        name: "fk_tax_codes_accounts_purchase_account_id",
                        column: x => x.purchase_account_id,
                        principalTable: "accounts",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_tax_codes_accounts_sales_account_id",
                        column: x => x.sales_account_id,
                        principalTable: "accounts",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_tax_codes_companies_company_id",
                        column: x => x.company_id,
                        principalTable: "companies",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "tax_rates",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    tenant_id = table.Column<Guid>(type: "uuid", nullable: false),
                    tax_code_id = table.Column<Guid>(type: "uuid", nullable: false),
                    effective_from = table.Column<DateOnly>(type: "date", nullable: false),
                    rate_percent = table.Column<decimal>(type: "numeric(9,4)", precision: 9, scale: 4, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_tax_rates", x => x.id);
                    table.ForeignKey(
                        name: "fk_tax_rates_tax_codes_tax_code_id",
                        column: x => x.tax_code_id,
                        principalTable: "tax_codes",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "ix_fiscal_years_closing_journal_id",
                table: "fiscal_years",
                column: "closing_journal_id");

            migrationBuilder.CreateIndex(
                name: "ix_companies_exchange_gain_loss_account_id",
                table: "companies",
                column: "exchange_gain_loss_account_id");

            migrationBuilder.CreateIndex(
                name: "ix_companies_payables_account_id",
                table: "companies",
                column: "payables_account_id");

            migrationBuilder.CreateIndex(
                name: "ix_companies_receivables_account_id",
                table: "companies",
                column: "receivables_account_id");

            migrationBuilder.CreateIndex(
                name: "ix_companies_retained_earnings_account_id",
                table: "companies",
                column: "retained_earnings_account_id");

            migrationBuilder.CreateIndex(
                name: "ix_companies_suspense_account_id",
                table: "companies",
                column: "suspense_account_id");

            migrationBuilder.CreateIndex(
                name: "ix_companies_withholding_vat_tax_code_id",
                table: "companies",
                column: "withholding_vat_tax_code_id");

            migrationBuilder.CreateIndex(
                name: "ix_approval_limits_company_id",
                table: "approval_limits",
                column: "company_id");

            migrationBuilder.CreateIndex(
                name: "ix_approval_limits_tenant_id_company_id_document_type_user_id",
                table: "approval_limits",
                columns: new[] { "tenant_id", "company_id", "document_type", "user_id" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ix_tax_codes_company_id",
                table: "tax_codes",
                column: "company_id");

            migrationBuilder.CreateIndex(
                name: "ix_tax_codes_purchase_account_id",
                table: "tax_codes",
                column: "purchase_account_id");

            migrationBuilder.CreateIndex(
                name: "ix_tax_codes_sales_account_id",
                table: "tax_codes",
                column: "sales_account_id");

            migrationBuilder.CreateIndex(
                name: "ix_tax_codes_tenant_id_company_id_code",
                table: "tax_codes",
                columns: new[] { "tenant_id", "company_id", "code" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ix_tax_rates_tax_code_id_effective_from",
                table: "tax_rates",
                columns: new[] { "tax_code_id", "effective_from" },
                unique: true);

            migrationBuilder.AddForeignKey(
                name: "fk_companies_accounts_exchange_gain_loss_account_id",
                table: "companies",
                column: "exchange_gain_loss_account_id",
                principalTable: "accounts",
                principalColumn: "id",
                onDelete: ReferentialAction.Restrict);

            migrationBuilder.AddForeignKey(
                name: "fk_companies_accounts_payables_account_id",
                table: "companies",
                column: "payables_account_id",
                principalTable: "accounts",
                principalColumn: "id",
                onDelete: ReferentialAction.Restrict);

            migrationBuilder.AddForeignKey(
                name: "fk_companies_accounts_receivables_account_id",
                table: "companies",
                column: "receivables_account_id",
                principalTable: "accounts",
                principalColumn: "id",
                onDelete: ReferentialAction.Restrict);

            migrationBuilder.AddForeignKey(
                name: "fk_companies_accounts_retained_earnings_account_id",
                table: "companies",
                column: "retained_earnings_account_id",
                principalTable: "accounts",
                principalColumn: "id",
                onDelete: ReferentialAction.Restrict);

            migrationBuilder.AddForeignKey(
                name: "fk_companies_accounts_suspense_account_id",
                table: "companies",
                column: "suspense_account_id",
                principalTable: "accounts",
                principalColumn: "id",
                onDelete: ReferentialAction.Restrict);

            migrationBuilder.AddForeignKey(
                name: "fk_companies_tax_codes_withholding_vat_tax_code_id",
                table: "companies",
                column: "withholding_vat_tax_code_id",
                principalTable: "tax_codes",
                principalColumn: "id",
                onDelete: ReferentialAction.Restrict);

            migrationBuilder.AddForeignKey(
                name: "fk_fiscal_years_journal_entries_closing_journal_id",
                table: "fiscal_years",
                column: "closing_journal_id",
                principalTable: "journal_entries",
                principalColumn: "id",
                onDelete: ReferentialAction.Restrict);

            // Existing accounts get the default statement category for their type.
            migrationBuilder.Sql("""
                ALTER TABLE accounts NO FORCE ROW LEVEL SECURITY;
                UPDATE accounts SET category = CASE type
                    WHEN 'Asset' THEN 'OtherCurrentAsset'
                    WHEN 'Liability' THEN 'OtherCurrentLiability'
                    WHEN 'Equity' THEN 'OtherEquity'
                    WHEN 'Revenue' THEN 'Revenue'
                    ELSE 'OperatingExpense' END
                WHERE category = '';
                ALTER TABLE accounts FORCE ROW LEVEL SECURITY;
                """);

            migrationBuilder.EnableTenantIsolation("tax_codes", "tax_rates", "approval_limits");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DisableTenantIsolation("tax_codes", "tax_rates", "approval_limits");

            migrationBuilder.DropForeignKey(
                name: "fk_companies_accounts_exchange_gain_loss_account_id",
                table: "companies");

            migrationBuilder.DropForeignKey(
                name: "fk_companies_accounts_payables_account_id",
                table: "companies");

            migrationBuilder.DropForeignKey(
                name: "fk_companies_accounts_receivables_account_id",
                table: "companies");

            migrationBuilder.DropForeignKey(
                name: "fk_companies_accounts_retained_earnings_account_id",
                table: "companies");

            migrationBuilder.DropForeignKey(
                name: "fk_companies_accounts_suspense_account_id",
                table: "companies");

            migrationBuilder.DropForeignKey(
                name: "fk_companies_tax_codes_withholding_vat_tax_code_id",
                table: "companies");

            migrationBuilder.DropForeignKey(
                name: "fk_fiscal_years_journal_entries_closing_journal_id",
                table: "fiscal_years");

            migrationBuilder.DropTable(
                name: "approval_limits");

            migrationBuilder.DropTable(
                name: "tax_rates");

            migrationBuilder.DropTable(
                name: "tax_codes");

            migrationBuilder.DropIndex(
                name: "ix_fiscal_years_closing_journal_id",
                table: "fiscal_years");

            migrationBuilder.DropIndex(
                name: "ix_companies_exchange_gain_loss_account_id",
                table: "companies");

            migrationBuilder.DropIndex(
                name: "ix_companies_payables_account_id",
                table: "companies");

            migrationBuilder.DropIndex(
                name: "ix_companies_receivables_account_id",
                table: "companies");

            migrationBuilder.DropIndex(
                name: "ix_companies_retained_earnings_account_id",
                table: "companies");

            migrationBuilder.DropIndex(
                name: "ix_companies_suspense_account_id",
                table: "companies");

            migrationBuilder.DropIndex(
                name: "ix_companies_withholding_vat_tax_code_id",
                table: "companies");

            migrationBuilder.DropColumn(
                name: "closing_journal_id",
                table: "fiscal_years");

            migrationBuilder.DropColumn(
                name: "is_closed",
                table: "fiscal_years");

            migrationBuilder.DropColumn(
                name: "exchange_gain_loss_account_id",
                table: "companies");

            migrationBuilder.DropColumn(
                name: "is_withholding_vat_agent",
                table: "companies");

            migrationBuilder.DropColumn(
                name: "payables_account_id",
                table: "companies");

            migrationBuilder.DropColumn(
                name: "receivables_account_id",
                table: "companies");

            migrationBuilder.DropColumn(
                name: "retained_earnings_account_id",
                table: "companies");

            migrationBuilder.DropColumn(
                name: "suspense_account_id",
                table: "companies");

            migrationBuilder.DropColumn(
                name: "withholding_vat_tax_code_id",
                table: "companies");

            migrationBuilder.DropColumn(
                name: "category",
                table: "accounts");
        }
    }
}
