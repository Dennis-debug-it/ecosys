using Ecosys.Finance.Infrastructure.Persistence;
using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Ecosys.Finance.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class EnterpriseFeatures : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "consolidation_groups",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    tenant_id = table.Column<Guid>(type: "uuid", nullable: false),
                    name = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                    parent_company_id = table.Column<Guid>(type: "uuid", nullable: false),
                    currency = table.Column<string>(type: "character(3)", fixedLength: true, maxLength: 3, nullable: false),
                    members = table.Column<string>(type: "jsonb", nullable: false),
                    xmin = table.Column<uint>(type: "xid", rowVersion: true, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_consolidation_groups", x => x.id);
                    table.ForeignKey(
                        name: "fk_consolidation_groups_companies_parent_company_id",
                        column: x => x.parent_company_id,
                        principalTable: "companies",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "integration_account_maps",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    tenant_id = table.Column<Guid>(type: "uuid", nullable: false),
                    company_id = table.Column<Guid>(type: "uuid", nullable: false),
                    source = table.Column<string>(type: "character varying(50)", maxLength: 50, nullable: false),
                    key = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false),
                    account_id = table.Column<Guid>(type: "uuid", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_integration_account_maps", x => x.id);
                    table.ForeignKey(
                        name: "fk_integration_account_maps_accounts_account_id",
                        column: x => x.account_id,
                        principalTable: "accounts",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_integration_account_maps_companies_company_id",
                        column: x => x.company_id,
                        principalTable: "companies",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "integration_events",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    tenant_id = table.Column<Guid>(type: "uuid", nullable: false),
                    company_id = table.Column<Guid>(type: "uuid", nullable: false),
                    source = table.Column<string>(type: "character varying(50)", maxLength: 50, nullable: false),
                    event_id = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                    event_type = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false),
                    occurred_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    payload = table.Column<string>(type: "jsonb", nullable: false),
                    payload_hash = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    status = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                    attempts = table.Column<int>(type: "integer", nullable: false),
                    last_error = table.Column<string>(type: "character varying(1000)", maxLength: 1000, nullable: true),
                    error_code = table.Column<string>(type: "character varying(50)", maxLength: 50, nullable: true),
                    received_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    next_attempt_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    processed_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    journal_entry_id = table.Column<Guid>(type: "uuid", nullable: true),
                    ignored_by = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: true),
                    ignore_reason = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: true),
                    xmin = table.Column<uint>(type: "xid", rowVersion: true, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_integration_events", x => x.id);
                    table.ForeignKey(
                        name: "fk_integration_events_companies_company_id",
                        column: x => x.company_id,
                        principalTable: "companies",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_integration_events_journal_entries_journal_entry_id",
                        column: x => x.journal_entry_id,
                        principalTable: "journal_entries",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "intercompany_accounts",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    tenant_id = table.Column<Guid>(type: "uuid", nullable: false),
                    company_id = table.Column<Guid>(type: "uuid", nullable: false),
                    counterparty_company_id = table.Column<Guid>(type: "uuid", nullable: false),
                    account_id = table.Column<Guid>(type: "uuid", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_intercompany_accounts", x => x.id);
                    table.ForeignKey(
                        name: "fk_intercompany_accounts_accounts_account_id",
                        column: x => x.account_id,
                        principalTable: "accounts",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_intercompany_accounts_companies_company_id",
                        column: x => x.company_id,
                        principalTable: "companies",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_intercompany_accounts_companies_counterparty_company_id",
                        column: x => x.counterparty_company_id,
                        principalTable: "companies",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "intercompany_transactions",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    tenant_id = table.Column<Guid>(type: "uuid", nullable: false),
                    number = table.Column<string>(type: "character varying(30)", maxLength: 30, nullable: true),
                    source_company_id = table.Column<Guid>(type: "uuid", nullable: false),
                    target_company_id = table.Column<Guid>(type: "uuid", nullable: false),
                    date = table.Column<DateOnly>(type: "date", nullable: false),
                    description = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: false),
                    reference = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: true),
                    source_lines = table.Column<string>(type: "jsonb", nullable: false),
                    target_lines = table.Column<string>(type: "jsonb", nullable: false),
                    exchange_rate = table.Column<decimal>(type: "numeric(18,8)", precision: 18, scale: 8, nullable: false),
                    source_amount = table.Column<decimal>(type: "numeric(19,4)", precision: 19, scale: 4, nullable: false),
                    target_amount = table.Column<decimal>(type: "numeric(19,4)", precision: 19, scale: 4, nullable: false),
                    source_journal_id = table.Column<Guid>(type: "uuid", nullable: true),
                    target_journal_id = table.Column<Guid>(type: "uuid", nullable: true),
                    created_by = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false),
                    created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_intercompany_transactions", x => x.id);
                    table.ForeignKey(
                        name: "fk_intercompany_transactions_companies_source_company_id",
                        column: x => x.source_company_id,
                        principalTable: "companies",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_intercompany_transactions_companies_target_company_id",
                        column: x => x.target_company_id,
                        principalTable: "companies",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_intercompany_transactions_journal_entries_source_journal_id",
                        column: x => x.source_journal_id,
                        principalTable: "journal_entries",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_intercompany_transactions_journal_entries_target_journal_id",
                        column: x => x.target_journal_id,
                        principalTable: "journal_entries",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "consolidation_adjustments",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    tenant_id = table.Column<Guid>(type: "uuid", nullable: false),
                    group_id = table.Column<Guid>(type: "uuid", nullable: false),
                    date = table.Column<DateOnly>(type: "date", nullable: false),
                    description = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: false),
                    lines = table.Column<string>(type: "jsonb", nullable: false),
                    created_by = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false),
                    created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_consolidation_adjustments", x => x.id);
                    table.ForeignKey(
                        name: "fk_consolidation_adjustments_consolidation_groups_group_id",
                        column: x => x.group_id,
                        principalTable: "consolidation_groups",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "ix_consolidation_adjustments_group_id_date",
                table: "consolidation_adjustments",
                columns: new[] { "group_id", "date" });

            migrationBuilder.CreateIndex(
                name: "ix_consolidation_groups_parent_company_id",
                table: "consolidation_groups",
                column: "parent_company_id");

            migrationBuilder.CreateIndex(
                name: "ix_consolidation_groups_tenant_id_name",
                table: "consolidation_groups",
                columns: new[] { "tenant_id", "name" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ix_integration_account_maps_account_id",
                table: "integration_account_maps",
                column: "account_id");

            migrationBuilder.CreateIndex(
                name: "ix_integration_account_maps_company_id_source_key",
                table: "integration_account_maps",
                columns: new[] { "company_id", "source", "key" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ix_integration_events_company_id_source_event_id",
                table: "integration_events",
                columns: new[] { "company_id", "source", "event_id" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ix_integration_events_journal_entry_id",
                table: "integration_events",
                column: "journal_entry_id");

            migrationBuilder.CreateIndex(
                name: "ix_integration_events_tenant_id_status_next_attempt_at",
                table: "integration_events",
                columns: new[] { "tenant_id", "status", "next_attempt_at" });

            migrationBuilder.CreateIndex(
                name: "ix_intercompany_accounts_account_id",
                table: "intercompany_accounts",
                column: "account_id");

            migrationBuilder.CreateIndex(
                name: "ix_intercompany_accounts_company_id_counterparty_company_id",
                table: "intercompany_accounts",
                columns: new[] { "company_id", "counterparty_company_id" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ix_intercompany_accounts_counterparty_company_id",
                table: "intercompany_accounts",
                column: "counterparty_company_id");

            migrationBuilder.CreateIndex(
                name: "ix_intercompany_transactions_source_company_id_date",
                table: "intercompany_transactions",
                columns: new[] { "source_company_id", "date" });

            migrationBuilder.CreateIndex(
                name: "ix_intercompany_transactions_source_journal_id",
                table: "intercompany_transactions",
                column: "source_journal_id");

            migrationBuilder.CreateIndex(
                name: "ix_intercompany_transactions_target_company_id_date",
                table: "intercompany_transactions",
                columns: new[] { "target_company_id", "date" });

            migrationBuilder.CreateIndex(
                name: "ix_intercompany_transactions_target_journal_id",
                table: "intercompany_transactions",
                column: "target_journal_id");

            migrationBuilder.EnableTenantIsolation("integration_events", "integration_account_maps", "intercompany_accounts", "intercompany_transactions", "consolidation_groups", "consolidation_adjustments");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DisableTenantIsolation("integration_events", "integration_account_maps", "intercompany_accounts", "intercompany_transactions", "consolidation_groups", "consolidation_adjustments");

            migrationBuilder.DropTable(
                name: "consolidation_adjustments");

            migrationBuilder.DropTable(
                name: "integration_account_maps");

            migrationBuilder.DropTable(
                name: "integration_events");

            migrationBuilder.DropTable(
                name: "intercompany_accounts");

            migrationBuilder.DropTable(
                name: "intercompany_transactions");

            migrationBuilder.DropTable(
                name: "consolidation_groups");
        }
    }
}
