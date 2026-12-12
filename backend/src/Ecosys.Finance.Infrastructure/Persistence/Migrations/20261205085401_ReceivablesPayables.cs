using Ecosys.Finance.Infrastructure.Persistence;
using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Ecosys.Finance.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class ReceivablesPayables : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "parties",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    tenant_id = table.Column<Guid>(type: "uuid", nullable: false),
                    company_id = table.Column<Guid>(type: "uuid", nullable: false),
                    ledger = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                    code = table.Column<string>(type: "character varying(30)", maxLength: 30, nullable: false),
                    name = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                    tax_pin = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: true),
                    email = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: true),
                    phone = table.Column<string>(type: "character varying(30)", maxLength: 30, nullable: true),
                    address = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: true),
                    currency_code = table.Column<string>(type: "character(3)", fixedLength: true, maxLength: 3, nullable: false),
                    control_account_id = table.Column<Guid>(type: "uuid", nullable: false),
                    payment_terms_days = table.Column<int>(type: "integer", nullable: false),
                    credit_limit = table.Column<decimal>(type: "numeric(19,4)", precision: 19, scale: 4, nullable: true),
                    withholding_vat_tax_code_id = table.Column<Guid>(type: "uuid", nullable: true),
                    withholding_income_tax_code_id = table.Column<Guid>(type: "uuid", nullable: true),
                    bank_name = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: true),
                    bank_account_name = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: true),
                    bank_account_number = table.Column<string>(type: "character varying(50)", maxLength: 50, nullable: true),
                    bank_branch_code = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: true),
                    external_system = table.Column<string>(type: "character varying(50)", maxLength: 50, nullable: true),
                    external_id = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: true),
                    is_active = table.Column<bool>(type: "boolean", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_parties", x => x.id);
                    table.ForeignKey(
                        name: "fk_parties_accounts_control_account_id",
                        column: x => x.control_account_id,
                        principalTable: "accounts",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_parties_companies_company_id",
                        column: x => x.company_id,
                        principalTable: "companies",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_parties_currencies_currency_code",
                        column: x => x.currency_code,
                        principalTable: "currencies",
                        principalColumn: "code",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_parties_tax_codes_withholding_income_tax_code_id",
                        column: x => x.withholding_income_tax_code_id,
                        principalTable: "tax_codes",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_parties_tax_codes_withholding_vat_tax_code_id",
                        column: x => x.withholding_vat_tax_code_id,
                        principalTable: "tax_codes",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "bank_detail_changes",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    tenant_id = table.Column<Guid>(type: "uuid", nullable: false),
                    company_id = table.Column<Guid>(type: "uuid", nullable: false),
                    party_id = table.Column<Guid>(type: "uuid", nullable: false),
                    bank_name = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: true),
                    bank_account_name = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: true),
                    bank_account_number = table.Column<string>(type: "character varying(50)", maxLength: 50, nullable: true),
                    bank_branch_code = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: true),
                    requested_by = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false),
                    requested_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    approved_by = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: true),
                    approved_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_bank_detail_changes", x => x.id);
                    table.ForeignKey(
                        name: "fk_bank_detail_changes_parties_party_id",
                        column: x => x.party_id,
                        principalTable: "parties",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "settlements",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    tenant_id = table.Column<Guid>(type: "uuid", nullable: false),
                    company_id = table.Column<Guid>(type: "uuid", nullable: false),
                    ledger = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                    party_id = table.Column<Guid>(type: "uuid", nullable: false),
                    status = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                    number = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: true),
                    date = table.Column<DateOnly>(type: "date", nullable: false),
                    bank_account_id = table.Column<Guid>(type: "uuid", nullable: false),
                    currency_code = table.Column<string>(type: "character(3)", fixedLength: true, maxLength: 3, nullable: false),
                    exchange_rate = table.Column<decimal>(type: "numeric(18,8)", precision: 18, scale: 8, nullable: false),
                    cash_amount = table.Column<decimal>(type: "numeric(19,4)", precision: 19, scale: 4, nullable: false),
                    withholding_amount = table.Column<decimal>(type: "numeric(19,4)", precision: 19, scale: 4, nullable: false),
                    method = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                    reference = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: true),
                    description = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: true),
                    base_total = table.Column<decimal>(type: "numeric(19,4)", precision: 19, scale: 4, nullable: false),
                    allocated_amount = table.Column<decimal>(type: "numeric(19,4)", precision: 19, scale: 4, nullable: false),
                    allocated_base = table.Column<decimal>(type: "numeric(19,4)", precision: 19, scale: 4, nullable: false),
                    control_account_id = table.Column<Guid>(type: "uuid", nullable: true),
                    journal_id = table.Column<Guid>(type: "uuid", nullable: true),
                    created_by = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false),
                    created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    submitted_by = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: true),
                    submitted_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    posted_by = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: true),
                    posted_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    voided_by = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: true),
                    voided_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    void_date = table.Column<DateOnly>(type: "date", nullable: true),
                    void_reason = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: true),
                    xmin = table.Column<uint>(type: "xid", rowVersion: true, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_settlements", x => x.id);
                    table.CheckConstraint("ck_settlements_allocation", "allocated_amount >= 0 AND allocated_amount <= cash_amount + withholding_amount");
                    table.CheckConstraint("ck_settlements_posted_complete", "status NOT IN ('Posted', 'Voided') OR (number IS NOT NULL AND journal_id IS NOT NULL AND control_account_id IS NOT NULL)");
                    table.ForeignKey(
                        name: "fk_settlements_accounts_bank_account_id",
                        column: x => x.bank_account_id,
                        principalTable: "accounts",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_settlements_accounts_control_account_id",
                        column: x => x.control_account_id,
                        principalTable: "accounts",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_settlements_companies_company_id",
                        column: x => x.company_id,
                        principalTable: "companies",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_settlements_currencies_currency_code",
                        column: x => x.currency_code,
                        principalTable: "currencies",
                        principalColumn: "code",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_settlements_journal_entries_journal_id",
                        column: x => x.journal_id,
                        principalTable: "journal_entries",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_settlements_parties_party_id",
                        column: x => x.party_id,
                        principalTable: "parties",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "trade_documents",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    tenant_id = table.Column<Guid>(type: "uuid", nullable: false),
                    company_id = table.Column<Guid>(type: "uuid", nullable: false),
                    ledger = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                    kind = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                    party_id = table.Column<Guid>(type: "uuid", nullable: false),
                    status = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                    number = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: true),
                    date = table.Column<DateOnly>(type: "date", nullable: false),
                    due_date = table.Column<DateOnly>(type: "date", nullable: false),
                    currency_code = table.Column<string>(type: "character(3)", fixedLength: true, maxLength: 3, nullable: false),
                    exchange_rate = table.Column<decimal>(type: "numeric(18,8)", precision: 18, scale: 8, nullable: false),
                    reference = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: true),
                    description = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: true),
                    original_document_id = table.Column<Guid>(type: "uuid", nullable: true),
                    net_amount = table.Column<decimal>(type: "numeric(19,4)", precision: 19, scale: 4, nullable: false),
                    tax_amount = table.Column<decimal>(type: "numeric(19,4)", precision: 19, scale: 4, nullable: false),
                    total = table.Column<decimal>(type: "numeric(19,4)", precision: 19, scale: 4, nullable: false),
                    base_total = table.Column<decimal>(type: "numeric(19,4)", precision: 19, scale: 4, nullable: false),
                    allocated_amount = table.Column<decimal>(type: "numeric(19,4)", precision: 19, scale: 4, nullable: false),
                    allocated_base = table.Column<decimal>(type: "numeric(19,4)", precision: 19, scale: 4, nullable: false),
                    control_account_id = table.Column<Guid>(type: "uuid", nullable: true),
                    journal_id = table.Column<Guid>(type: "uuid", nullable: true),
                    created_by = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false),
                    created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    submitted_by = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: true),
                    submitted_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    posted_by = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: true),
                    posted_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    voided_by = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: true),
                    voided_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    void_date = table.Column<DateOnly>(type: "date", nullable: true),
                    void_reason = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: true),
                    xmin = table.Column<uint>(type: "xid", rowVersion: true, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_trade_documents", x => x.id);
                    table.CheckConstraint("ck_trade_documents_allocation", "allocated_amount >= 0 AND allocated_amount <= total");
                    table.CheckConstraint("ck_trade_documents_posted_complete", "status NOT IN ('Posted', 'Voided') OR (number IS NOT NULL AND journal_id IS NOT NULL AND control_account_id IS NOT NULL)");
                    table.ForeignKey(
                        name: "fk_trade_documents_accounts_control_account_id",
                        column: x => x.control_account_id,
                        principalTable: "accounts",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_trade_documents_companies_company_id",
                        column: x => x.company_id,
                        principalTable: "companies",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_trade_documents_currencies_currency_code",
                        column: x => x.currency_code,
                        principalTable: "currencies",
                        principalColumn: "code",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_trade_documents_journal_entries_journal_id",
                        column: x => x.journal_id,
                        principalTable: "journal_entries",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_trade_documents_parties_party_id",
                        column: x => x.party_id,
                        principalTable: "parties",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_trade_documents_trade_documents_original_document_id",
                        column: x => x.original_document_id,
                        principalTable: "trade_documents",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "settlement_withholdings",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    tenant_id = table.Column<Guid>(type: "uuid", nullable: false),
                    settlement_id = table.Column<Guid>(type: "uuid", nullable: false),
                    tax_code_id = table.Column<Guid>(type: "uuid", nullable: false),
                    amount = table.Column<decimal>(type: "numeric(19,4)", precision: 19, scale: 4, nullable: false),
                    certificate_number = table.Column<string>(type: "character varying(50)", maxLength: 50, nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_settlement_withholdings", x => x.id);
                    table.ForeignKey(
                        name: "fk_settlement_withholdings_settlements_settlement_id",
                        column: x => x.settlement_id,
                        principalTable: "settlements",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "fk_settlement_withholdings_tax_codes_tax_code_id",
                        column: x => x.tax_code_id,
                        principalTable: "tax_codes",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "allocations",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    tenant_id = table.Column<Guid>(type: "uuid", nullable: false),
                    company_id = table.Column<Guid>(type: "uuid", nullable: false),
                    ledger = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                    party_id = table.Column<Guid>(type: "uuid", nullable: false),
                    source_type = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                    source_id = table.Column<Guid>(type: "uuid", nullable: false),
                    target_document_id = table.Column<Guid>(type: "uuid", nullable: false),
                    date = table.Column<DateOnly>(type: "date", nullable: false),
                    amount = table.Column<decimal>(type: "numeric(19,4)", precision: 19, scale: 4, nullable: false),
                    target_base = table.Column<decimal>(type: "numeric(19,4)", precision: 19, scale: 4, nullable: false),
                    source_base = table.Column<decimal>(type: "numeric(19,4)", precision: 19, scale: 4, nullable: false),
                    exchange_difference = table.Column<decimal>(type: "numeric(19,4)", precision: 19, scale: 4, nullable: false),
                    exchange_journal_id = table.Column<Guid>(type: "uuid", nullable: true),
                    created_by = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false),
                    created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    reversed_date = table.Column<DateOnly>(type: "date", nullable: true),
                    reversed_by = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: true),
                    reversed_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_allocations", x => x.id);
                    table.CheckConstraint("ck_allocations_positive", "amount > 0");
                    table.ForeignKey(
                        name: "fk_allocations_companies_company_id",
                        column: x => x.company_id,
                        principalTable: "companies",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_allocations_journal_entries_exchange_journal_id",
                        column: x => x.exchange_journal_id,
                        principalTable: "journal_entries",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_allocations_parties_party_id",
                        column: x => x.party_id,
                        principalTable: "parties",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_allocations_trade_documents_target_document_id",
                        column: x => x.target_document_id,
                        principalTable: "trade_documents",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "settlement_lines",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    tenant_id = table.Column<Guid>(type: "uuid", nullable: false),
                    settlement_id = table.Column<Guid>(type: "uuid", nullable: false),
                    line_number = table.Column<int>(type: "integer", nullable: false),
                    document_id = table.Column<Guid>(type: "uuid", nullable: false),
                    amount = table.Column<decimal>(type: "numeric(19,4)", precision: 19, scale: 4, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_settlement_lines", x => x.id);
                    table.ForeignKey(
                        name: "fk_settlement_lines_settlements_settlement_id",
                        column: x => x.settlement_id,
                        principalTable: "settlements",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "fk_settlement_lines_trade_documents_document_id",
                        column: x => x.document_id,
                        principalTable: "trade_documents",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "trade_document_lines",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    tenant_id = table.Column<Guid>(type: "uuid", nullable: false),
                    document_id = table.Column<Guid>(type: "uuid", nullable: false),
                    line_number = table.Column<int>(type: "integer", nullable: false),
                    account_id = table.Column<Guid>(type: "uuid", nullable: false),
                    description = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: false),
                    quantity = table.Column<decimal>(type: "numeric(19,4)", precision: 19, scale: 4, nullable: false),
                    unit_price = table.Column<decimal>(type: "numeric(19,4)", precision: 19, scale: 4, nullable: false),
                    discount_percent = table.Column<decimal>(type: "numeric(9,4)", precision: 9, scale: 4, nullable: false),
                    tax_code_id = table.Column<Guid>(type: "uuid", nullable: true),
                    withholding_tax_code_id = table.Column<Guid>(type: "uuid", nullable: true),
                    branch_id = table.Column<Guid>(type: "uuid", nullable: true),
                    net_amount = table.Column<decimal>(type: "numeric(19,4)", precision: 19, scale: 4, nullable: false),
                    tax_amount = table.Column<decimal>(type: "numeric(19,4)", precision: 19, scale: 4, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_trade_document_lines", x => x.id);
                    table.ForeignKey(
                        name: "fk_trade_document_lines_accounts_account_id",
                        column: x => x.account_id,
                        principalTable: "accounts",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_trade_document_lines_branches_branch_id",
                        column: x => x.branch_id,
                        principalTable: "branches",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_trade_document_lines_tax_codes_tax_code_id",
                        column: x => x.tax_code_id,
                        principalTable: "tax_codes",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_trade_document_lines_tax_codes_withholding_tax_code_id",
                        column: x => x.withholding_tax_code_id,
                        principalTable: "tax_codes",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_trade_document_lines_trade_documents_document_id",
                        column: x => x.document_id,
                        principalTable: "trade_documents",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "ix_allocations_company_id",
                table: "allocations",
                column: "company_id");

            migrationBuilder.CreateIndex(
                name: "ix_allocations_exchange_journal_id",
                table: "allocations",
                column: "exchange_journal_id");

            migrationBuilder.CreateIndex(
                name: "ix_allocations_party_id",
                table: "allocations",
                column: "party_id");

            migrationBuilder.CreateIndex(
                name: "ix_allocations_target_document_id",
                table: "allocations",
                column: "target_document_id");

            migrationBuilder.CreateIndex(
                name: "ix_allocations_tenant_id_company_id_ledger_party_id",
                table: "allocations",
                columns: new[] { "tenant_id", "company_id", "ledger", "party_id" });

            migrationBuilder.CreateIndex(
                name: "ix_allocations_tenant_id_source_id",
                table: "allocations",
                columns: new[] { "tenant_id", "source_id" });

            migrationBuilder.CreateIndex(
                name: "ix_allocations_tenant_id_target_document_id",
                table: "allocations",
                columns: new[] { "tenant_id", "target_document_id" });

            migrationBuilder.CreateIndex(
                name: "ix_bank_detail_changes_party_id",
                table: "bank_detail_changes",
                column: "party_id");

            migrationBuilder.CreateIndex(
                name: "ix_bank_detail_changes_tenant_id_party_id",
                table: "bank_detail_changes",
                columns: new[] { "tenant_id", "party_id" });

            migrationBuilder.CreateIndex(
                name: "ix_parties_company_id",
                table: "parties",
                column: "company_id");

            migrationBuilder.CreateIndex(
                name: "ix_parties_control_account_id",
                table: "parties",
                column: "control_account_id");

            migrationBuilder.CreateIndex(
                name: "ix_parties_currency_code",
                table: "parties",
                column: "currency_code");

            migrationBuilder.CreateIndex(
                name: "ix_parties_tenant_id_company_id_ledger_code",
                table: "parties",
                columns: new[] { "tenant_id", "company_id", "ledger", "code" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ix_parties_tenant_id_company_id_ledger_external_system_externa",
                table: "parties",
                columns: new[] { "tenant_id", "company_id", "ledger", "external_system", "external_id" },
                unique: true,
                filter: "external_system IS NOT NULL");

            migrationBuilder.CreateIndex(
                name: "ix_parties_withholding_income_tax_code_id",
                table: "parties",
                column: "withholding_income_tax_code_id");

            migrationBuilder.CreateIndex(
                name: "ix_parties_withholding_vat_tax_code_id",
                table: "parties",
                column: "withholding_vat_tax_code_id");

            migrationBuilder.CreateIndex(
                name: "ix_settlement_lines_document_id",
                table: "settlement_lines",
                column: "document_id");

            migrationBuilder.CreateIndex(
                name: "ix_settlement_lines_settlement_id_line_number",
                table: "settlement_lines",
                columns: new[] { "settlement_id", "line_number" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ix_settlement_withholdings_settlement_id_tax_code_id",
                table: "settlement_withholdings",
                columns: new[] { "settlement_id", "tax_code_id" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ix_settlement_withholdings_tax_code_id",
                table: "settlement_withholdings",
                column: "tax_code_id");

            migrationBuilder.CreateIndex(
                name: "ix_settlements_bank_account_id",
                table: "settlements",
                column: "bank_account_id");

            migrationBuilder.CreateIndex(
                name: "ix_settlements_company_id",
                table: "settlements",
                column: "company_id");

            migrationBuilder.CreateIndex(
                name: "ix_settlements_control_account_id",
                table: "settlements",
                column: "control_account_id");

            migrationBuilder.CreateIndex(
                name: "ix_settlements_currency_code",
                table: "settlements",
                column: "currency_code");

            migrationBuilder.CreateIndex(
                name: "ix_settlements_journal_id",
                table: "settlements",
                column: "journal_id");

            migrationBuilder.CreateIndex(
                name: "ix_settlements_party_id",
                table: "settlements",
                column: "party_id");

            migrationBuilder.CreateIndex(
                name: "ix_settlements_tenant_id_company_id_ledger_party_id_status",
                table: "settlements",
                columns: new[] { "tenant_id", "company_id", "ledger", "party_id", "status" });

            migrationBuilder.CreateIndex(
                name: "ix_settlements_tenant_id_company_id_number",
                table: "settlements",
                columns: new[] { "tenant_id", "company_id", "number" },
                unique: true,
                filter: "number IS NOT NULL");

            migrationBuilder.CreateIndex(
                name: "ix_trade_document_lines_account_id",
                table: "trade_document_lines",
                column: "account_id");

            migrationBuilder.CreateIndex(
                name: "ix_trade_document_lines_branch_id",
                table: "trade_document_lines",
                column: "branch_id");

            migrationBuilder.CreateIndex(
                name: "ix_trade_document_lines_document_id_line_number",
                table: "trade_document_lines",
                columns: new[] { "document_id", "line_number" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ix_trade_document_lines_tax_code_id",
                table: "trade_document_lines",
                column: "tax_code_id");

            migrationBuilder.CreateIndex(
                name: "ix_trade_document_lines_withholding_tax_code_id",
                table: "trade_document_lines",
                column: "withholding_tax_code_id");

            migrationBuilder.CreateIndex(
                name: "ix_trade_documents_company_id",
                table: "trade_documents",
                column: "company_id");

            migrationBuilder.CreateIndex(
                name: "ix_trade_documents_control_account_id",
                table: "trade_documents",
                column: "control_account_id");

            migrationBuilder.CreateIndex(
                name: "ix_trade_documents_currency_code",
                table: "trade_documents",
                column: "currency_code");

            migrationBuilder.CreateIndex(
                name: "ix_trade_documents_journal_id",
                table: "trade_documents",
                column: "journal_id");

            migrationBuilder.CreateIndex(
                name: "ix_trade_documents_original_document_id",
                table: "trade_documents",
                column: "original_document_id");

            migrationBuilder.CreateIndex(
                name: "ix_trade_documents_party_id",
                table: "trade_documents",
                column: "party_id");

            migrationBuilder.CreateIndex(
                name: "ix_trade_documents_tenant_id_company_id_ledger_party_id_status",
                table: "trade_documents",
                columns: new[] { "tenant_id", "company_id", "ledger", "party_id", "status" });

            migrationBuilder.CreateIndex(
                name: "ix_trade_documents_tenant_id_company_id_ledger_status_due_date",
                table: "trade_documents",
                columns: new[] { "tenant_id", "company_id", "ledger", "status", "due_date" });

            migrationBuilder.CreateIndex(
                name: "ix_trade_documents_tenant_id_company_id_number",
                table: "trade_documents",
                columns: new[] { "tenant_id", "company_id", "number" },
                unique: true,
                filter: "number IS NOT NULL");

            // A supplier's document number may be entered once per supplier, ignoring case, unless voided.
            migrationBuilder.Sql("""
                CREATE UNIQUE INDEX ux_trade_documents_supplier_reference
                    ON trade_documents (tenant_id, company_id, party_id, kind, lower(reference))
                    WHERE ledger = 'Payables' AND reference IS NOT NULL AND status <> 'Voided';
                """);
            migrationBuilder.EnableTenantIsolation("parties", "bank_detail_changes", "trade_documents", "trade_document_lines", "settlements", "settlement_withholdings", "settlement_lines", "allocations");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DisableTenantIsolation("parties", "bank_detail_changes", "trade_documents", "trade_document_lines", "settlements", "settlement_withholdings", "settlement_lines", "allocations");
            migrationBuilder.Sql("DROP INDEX IF EXISTS ux_trade_documents_supplier_reference;");

            migrationBuilder.DropTable(
                name: "allocations");

            migrationBuilder.DropTable(
                name: "bank_detail_changes");

            migrationBuilder.DropTable(
                name: "settlement_lines");

            migrationBuilder.DropTable(
                name: "settlement_withholdings");

            migrationBuilder.DropTable(
                name: "trade_document_lines");

            migrationBuilder.DropTable(
                name: "settlements");

            migrationBuilder.DropTable(
                name: "trade_documents");

            migrationBuilder.DropTable(
                name: "parties");
        }
    }
}
