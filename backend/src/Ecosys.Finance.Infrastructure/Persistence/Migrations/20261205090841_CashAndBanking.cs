using Ecosys.Finance.Infrastructure.Persistence;
using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Ecosys.Finance.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class CashAndBanking : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "bank_accounts",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    tenant_id = table.Column<Guid>(type: "uuid", nullable: false),
                    company_id = table.Column<Guid>(type: "uuid", nullable: false),
                    code = table.Column<string>(type: "character varying(30)", maxLength: 30, nullable: false),
                    name = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                    kind = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                    gl_account_id = table.Column<Guid>(type: "uuid", nullable: false),
                    currency_code = table.Column<string>(type: "character(3)", fixedLength: true, maxLength: 3, nullable: false),
                    bank_name = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: true),
                    account_number = table.Column<string>(type: "character varying(50)", maxLength: 50, nullable: true),
                    branch_code = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: true),
                    is_active = table.Column<bool>(type: "boolean", nullable: false),
                    reconciled_to = table.Column<DateOnly>(type: "date", nullable: true),
                    reconciled_balance = table.Column<decimal>(type: "numeric(19,4)", precision: 19, scale: 4, nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_bank_accounts", x => x.id);
                    table.ForeignKey(
                        name: "fk_bank_accounts_accounts_gl_account_id",
                        column: x => x.gl_account_id,
                        principalTable: "accounts",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_bank_accounts_companies_company_id",
                        column: x => x.company_id,
                        principalTable: "companies",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_bank_accounts_currencies_currency_code",
                        column: x => x.currency_code,
                        principalTable: "currencies",
                        principalColumn: "code",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "mpesa_endpoints",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    tenant_id = table.Column<Guid>(type: "uuid", nullable: false),
                    company_id = table.Column<Guid>(type: "uuid", nullable: false),
                    bank_account_id = table.Column<Guid>(type: "uuid", nullable: false),
                    short_code = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                    secret_hash = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    is_active = table.Column<bool>(type: "boolean", nullable: false),
                    created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_mpesa_endpoints", x => x.id);
                });

            migrationBuilder.CreateTable(
                name: "bank_reconciliations",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    tenant_id = table.Column<Guid>(type: "uuid", nullable: false),
                    company_id = table.Column<Guid>(type: "uuid", nullable: false),
                    bank_account_id = table.Column<Guid>(type: "uuid", nullable: false),
                    statement_date = table.Column<DateOnly>(type: "date", nullable: false),
                    statement_balance = table.Column<decimal>(type: "numeric(19,4)", precision: 19, scale: 4, nullable: false),
                    book_balance = table.Column<decimal>(type: "numeric(19,4)", precision: 19, scale: 4, nullable: false),
                    uncleared_receipts = table.Column<decimal>(type: "numeric(19,4)", precision: 19, scale: 4, nullable: false),
                    uncleared_payments = table.Column<decimal>(type: "numeric(19,4)", precision: 19, scale: 4, nullable: false),
                    completed_by = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false),
                    completed_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_bank_reconciliations", x => x.id);
                    table.ForeignKey(
                        name: "fk_bank_reconciliations_bank_accounts_bank_account_id",
                        column: x => x.bank_account_id,
                        principalTable: "bank_accounts",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "bank_statement_imports",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    tenant_id = table.Column<Guid>(type: "uuid", nullable: false),
                    company_id = table.Column<Guid>(type: "uuid", nullable: false),
                    bank_account_id = table.Column<Guid>(type: "uuid", nullable: false),
                    file_name = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                    line_count = table.Column<int>(type: "integer", nullable: false),
                    duplicate_count = table.Column<int>(type: "integer", nullable: false),
                    imported_by = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false),
                    imported_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_bank_statement_imports", x => x.id);
                    table.ForeignKey(
                        name: "fk_bank_statement_imports_bank_accounts_bank_account_id",
                        column: x => x.bank_account_id,
                        principalTable: "bank_accounts",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "bank_transfers",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    tenant_id = table.Column<Guid>(type: "uuid", nullable: false),
                    company_id = table.Column<Guid>(type: "uuid", nullable: false),
                    number = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: true),
                    from_bank_account_id = table.Column<Guid>(type: "uuid", nullable: false),
                    to_bank_account_id = table.Column<Guid>(type: "uuid", nullable: false),
                    date = table.Column<DateOnly>(type: "date", nullable: false),
                    amount = table.Column<decimal>(type: "numeric(19,4)", precision: 19, scale: 4, nullable: false),
                    to_amount = table.Column<decimal>(type: "numeric(19,4)", precision: 19, scale: 4, nullable: false),
                    from_rate = table.Column<decimal>(type: "numeric(18,8)", precision: 18, scale: 8, nullable: false),
                    to_rate = table.Column<decimal>(type: "numeric(18,8)", precision: 18, scale: 8, nullable: false),
                    reference = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: true),
                    description = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: true),
                    journal_id = table.Column<Guid>(type: "uuid", nullable: true),
                    created_by = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false),
                    created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    void_date = table.Column<DateOnly>(type: "date", nullable: true),
                    void_reason = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: true),
                    voided_by = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_bank_transfers", x => x.id);
                    table.ForeignKey(
                        name: "fk_bank_transfers_bank_accounts_from_bank_account_id",
                        column: x => x.from_bank_account_id,
                        principalTable: "bank_accounts",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_bank_transfers_bank_accounts_to_bank_account_id",
                        column: x => x.to_bank_account_id,
                        principalTable: "bank_accounts",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_bank_transfers_journal_entries_journal_id",
                        column: x => x.journal_id,
                        principalTable: "journal_entries",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "cashbook_entries",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    tenant_id = table.Column<Guid>(type: "uuid", nullable: false),
                    company_id = table.Column<Guid>(type: "uuid", nullable: false),
                    bank_account_id = table.Column<Guid>(type: "uuid", nullable: false),
                    direction = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                    number = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: true),
                    date = table.Column<DateOnly>(type: "date", nullable: false),
                    currency_code = table.Column<string>(type: "character(3)", fixedLength: true, maxLength: 3, nullable: false),
                    exchange_rate = table.Column<decimal>(type: "numeric(18,8)", precision: 18, scale: 8, nullable: false),
                    reference = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: true),
                    description = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: false),
                    total = table.Column<decimal>(type: "numeric(19,4)", precision: 19, scale: 4, nullable: false),
                    journal_id = table.Column<Guid>(type: "uuid", nullable: true),
                    created_by = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false),
                    created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    void_date = table.Column<DateOnly>(type: "date", nullable: true),
                    void_reason = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: true),
                    voided_by = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_cashbook_entries", x => x.id);
                    table.ForeignKey(
                        name: "fk_cashbook_entries_bank_accounts_bank_account_id",
                        column: x => x.bank_account_id,
                        principalTable: "bank_accounts",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_cashbook_entries_journal_entries_journal_id",
                        column: x => x.journal_id,
                        principalTable: "journal_entries",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "mpesa_transactions",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    tenant_id = table.Column<Guid>(type: "uuid", nullable: false),
                    company_id = table.Column<Guid>(type: "uuid", nullable: false),
                    bank_account_id = table.Column<Guid>(type: "uuid", nullable: false),
                    short_code = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                    trans_id = table.Column<string>(type: "character varying(30)", maxLength: 30, nullable: false),
                    trans_type = table.Column<string>(type: "character varying(30)", maxLength: 30, nullable: true),
                    trans_time = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    amount = table.Column<decimal>(type: "numeric(19,4)", precision: 19, scale: 4, nullable: false),
                    bill_ref_number = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: true),
                    msisdn = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: true),
                    payer_name = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: true),
                    raw_payload = table.Column<string>(type: "jsonb", nullable: false),
                    status = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                    customer_id = table.Column<Guid>(type: "uuid", nullable: true),
                    settlement_id = table.Column<Guid>(type: "uuid", nullable: true),
                    suspense_journal_id = table.Column<Guid>(type: "uuid", nullable: true),
                    attempts = table.Column<int>(type: "integer", nullable: false),
                    last_error = table.Column<string>(type: "character varying(1000)", maxLength: 1000, nullable: true),
                    received_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    processed_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    assigned_by = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: true),
                    xmin = table.Column<uint>(type: "xid", rowVersion: true, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_mpesa_transactions", x => x.id);
                    table.ForeignKey(
                        name: "fk_mpesa_transactions_bank_accounts_bank_account_id",
                        column: x => x.bank_account_id,
                        principalTable: "bank_accounts",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_mpesa_transactions_journal_entries_suspense_journal_id",
                        column: x => x.suspense_journal_id,
                        principalTable: "journal_entries",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_mpesa_transactions_parties_customer_id",
                        column: x => x.customer_id,
                        principalTable: "parties",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_mpesa_transactions_settlements_settlement_id",
                        column: x => x.settlement_id,
                        principalTable: "settlements",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "bank_statement_lines",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    tenant_id = table.Column<Guid>(type: "uuid", nullable: false),
                    company_id = table.Column<Guid>(type: "uuid", nullable: false),
                    bank_account_id = table.Column<Guid>(type: "uuid", nullable: false),
                    import_id = table.Column<Guid>(type: "uuid", nullable: false),
                    date = table.Column<DateOnly>(type: "date", nullable: false),
                    description = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: true),
                    reference = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: true),
                    amount = table.Column<decimal>(type: "numeric(19,4)", precision: 19, scale: 4, nullable: false),
                    balance = table.Column<decimal>(type: "numeric(19,4)", precision: 19, scale: 4, nullable: true),
                    hash = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    matched_journal_line_id = table.Column<Guid>(type: "uuid", nullable: true),
                    matched_by = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: true),
                    matched_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    reconciliation_id = table.Column<Guid>(type: "uuid", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_bank_statement_lines", x => x.id);
                    table.ForeignKey(
                        name: "fk_bank_statement_lines_bank_accounts_bank_account_id",
                        column: x => x.bank_account_id,
                        principalTable: "bank_accounts",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_bank_statement_lines_bank_reconciliations_reconciliation_id",
                        column: x => x.reconciliation_id,
                        principalTable: "bank_reconciliations",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_bank_statement_lines_bank_statement_imports_import_id",
                        column: x => x.import_id,
                        principalTable: "bank_statement_imports",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_bank_statement_lines_journal_lines_matched_journal_line_id",
                        column: x => x.matched_journal_line_id,
                        principalTable: "journal_lines",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "cashbook_lines",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    tenant_id = table.Column<Guid>(type: "uuid", nullable: false),
                    entry_id = table.Column<Guid>(type: "uuid", nullable: false),
                    line_number = table.Column<int>(type: "integer", nullable: false),
                    account_id = table.Column<Guid>(type: "uuid", nullable: false),
                    description = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: false),
                    amount = table.Column<decimal>(type: "numeric(19,4)", precision: 19, scale: 4, nullable: false),
                    tax_code_id = table.Column<Guid>(type: "uuid", nullable: true),
                    tax_amount = table.Column<decimal>(type: "numeric(19,4)", precision: 19, scale: 4, nullable: false),
                    branch_id = table.Column<Guid>(type: "uuid", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_cashbook_lines", x => x.id);
                    table.ForeignKey(
                        name: "fk_cashbook_lines_accounts_account_id",
                        column: x => x.account_id,
                        principalTable: "accounts",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_cashbook_lines_branches_branch_id",
                        column: x => x.branch_id,
                        principalTable: "branches",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_cashbook_lines_cashbook_entries_entry_id",
                        column: x => x.entry_id,
                        principalTable: "cashbook_entries",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "fk_cashbook_lines_tax_codes_tax_code_id",
                        column: x => x.tax_code_id,
                        principalTable: "tax_codes",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateIndex(
                name: "ix_bank_accounts_company_id",
                table: "bank_accounts",
                column: "company_id");

            migrationBuilder.CreateIndex(
                name: "ix_bank_accounts_currency_code",
                table: "bank_accounts",
                column: "currency_code");

            migrationBuilder.CreateIndex(
                name: "ix_bank_accounts_gl_account_id",
                table: "bank_accounts",
                column: "gl_account_id");

            migrationBuilder.CreateIndex(
                name: "ix_bank_accounts_tenant_id_company_id_code",
                table: "bank_accounts",
                columns: new[] { "tenant_id", "company_id", "code" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ix_bank_accounts_tenant_id_gl_account_id",
                table: "bank_accounts",
                columns: new[] { "tenant_id", "gl_account_id" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ix_bank_reconciliations_bank_account_id",
                table: "bank_reconciliations",
                column: "bank_account_id");

            migrationBuilder.CreateIndex(
                name: "ix_bank_reconciliations_tenant_id_bank_account_id_statement_da",
                table: "bank_reconciliations",
                columns: new[] { "tenant_id", "bank_account_id", "statement_date" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ix_bank_statement_imports_bank_account_id",
                table: "bank_statement_imports",
                column: "bank_account_id");

            migrationBuilder.CreateIndex(
                name: "ix_bank_statement_lines_bank_account_id",
                table: "bank_statement_lines",
                column: "bank_account_id");

            migrationBuilder.CreateIndex(
                name: "ix_bank_statement_lines_import_id",
                table: "bank_statement_lines",
                column: "import_id");

            migrationBuilder.CreateIndex(
                name: "ix_bank_statement_lines_matched_journal_line_id",
                table: "bank_statement_lines",
                column: "matched_journal_line_id");

            migrationBuilder.CreateIndex(
                name: "ix_bank_statement_lines_reconciliation_id",
                table: "bank_statement_lines",
                column: "reconciliation_id");

            migrationBuilder.CreateIndex(
                name: "ix_bank_statement_lines_tenant_id_bank_account_id_date",
                table: "bank_statement_lines",
                columns: new[] { "tenant_id", "bank_account_id", "date" });

            migrationBuilder.CreateIndex(
                name: "ix_bank_statement_lines_tenant_id_bank_account_id_hash",
                table: "bank_statement_lines",
                columns: new[] { "tenant_id", "bank_account_id", "hash" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ix_bank_statement_lines_tenant_id_matched_journal_line_id",
                table: "bank_statement_lines",
                columns: new[] { "tenant_id", "matched_journal_line_id" },
                unique: true,
                filter: "matched_journal_line_id IS NOT NULL");

            migrationBuilder.CreateIndex(
                name: "ix_bank_transfers_from_bank_account_id",
                table: "bank_transfers",
                column: "from_bank_account_id");

            migrationBuilder.CreateIndex(
                name: "ix_bank_transfers_journal_id",
                table: "bank_transfers",
                column: "journal_id");

            migrationBuilder.CreateIndex(
                name: "ix_bank_transfers_tenant_id_company_id_number",
                table: "bank_transfers",
                columns: new[] { "tenant_id", "company_id", "number" },
                unique: true,
                filter: "number IS NOT NULL");

            migrationBuilder.CreateIndex(
                name: "ix_bank_transfers_to_bank_account_id",
                table: "bank_transfers",
                column: "to_bank_account_id");

            migrationBuilder.CreateIndex(
                name: "ix_cashbook_entries_bank_account_id",
                table: "cashbook_entries",
                column: "bank_account_id");

            migrationBuilder.CreateIndex(
                name: "ix_cashbook_entries_journal_id",
                table: "cashbook_entries",
                column: "journal_id");

            migrationBuilder.CreateIndex(
                name: "ix_cashbook_entries_tenant_id_bank_account_id_date",
                table: "cashbook_entries",
                columns: new[] { "tenant_id", "bank_account_id", "date" });

            migrationBuilder.CreateIndex(
                name: "ix_cashbook_entries_tenant_id_company_id_number",
                table: "cashbook_entries",
                columns: new[] { "tenant_id", "company_id", "number" },
                unique: true,
                filter: "number IS NOT NULL");

            migrationBuilder.CreateIndex(
                name: "ix_cashbook_lines_account_id",
                table: "cashbook_lines",
                column: "account_id");

            migrationBuilder.CreateIndex(
                name: "ix_cashbook_lines_branch_id",
                table: "cashbook_lines",
                column: "branch_id");

            migrationBuilder.CreateIndex(
                name: "ix_cashbook_lines_entry_id_line_number",
                table: "cashbook_lines",
                columns: new[] { "entry_id", "line_number" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ix_cashbook_lines_tax_code_id",
                table: "cashbook_lines",
                column: "tax_code_id");

            migrationBuilder.CreateIndex(
                name: "ix_mpesa_endpoints_secret_hash",
                table: "mpesa_endpoints",
                column: "secret_hash",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ix_mpesa_endpoints_short_code",
                table: "mpesa_endpoints",
                column: "short_code",
                unique: true,
                filter: "is_active");

            migrationBuilder.CreateIndex(
                name: "ix_mpesa_endpoints_tenant_id",
                table: "mpesa_endpoints",
                column: "tenant_id");

            migrationBuilder.CreateIndex(
                name: "ix_mpesa_transactions_bank_account_id",
                table: "mpesa_transactions",
                column: "bank_account_id");

            migrationBuilder.CreateIndex(
                name: "ix_mpesa_transactions_customer_id",
                table: "mpesa_transactions",
                column: "customer_id");

            migrationBuilder.CreateIndex(
                name: "ix_mpesa_transactions_settlement_id",
                table: "mpesa_transactions",
                column: "settlement_id");

            migrationBuilder.CreateIndex(
                name: "ix_mpesa_transactions_suspense_journal_id",
                table: "mpesa_transactions",
                column: "suspense_journal_id");

            migrationBuilder.CreateIndex(
                name: "ix_mpesa_transactions_tenant_id_company_id_status",
                table: "mpesa_transactions",
                columns: new[] { "tenant_id", "company_id", "status" });

            migrationBuilder.CreateIndex(
                name: "ix_mpesa_transactions_tenant_id_short_code_trans_id",
                table: "mpesa_transactions",
                columns: new[] { "tenant_id", "short_code", "trans_id" },
                unique: true);

            // mpesa_endpoints stays without a tenant policy: callbacks are routed by it before the tenant is known.
            migrationBuilder.EnableTenantIsolation("bank_accounts", "bank_transfers", "cashbook_entries", "cashbook_lines", "bank_statement_imports", "bank_statement_lines", "bank_reconciliations", "mpesa_transactions");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DisableTenantIsolation("bank_accounts", "bank_transfers", "cashbook_entries", "cashbook_lines", "bank_statement_imports", "bank_statement_lines", "bank_reconciliations", "mpesa_transactions");

            migrationBuilder.DropTable(
                name: "bank_statement_lines");

            migrationBuilder.DropTable(
                name: "bank_transfers");

            migrationBuilder.DropTable(
                name: "cashbook_lines");

            migrationBuilder.DropTable(
                name: "mpesa_endpoints");

            migrationBuilder.DropTable(
                name: "mpesa_transactions");

            migrationBuilder.DropTable(
                name: "bank_reconciliations");

            migrationBuilder.DropTable(
                name: "bank_statement_imports");

            migrationBuilder.DropTable(
                name: "cashbook_entries");

            migrationBuilder.DropTable(
                name: "bank_accounts");
        }
    }
}
