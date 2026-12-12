using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Ecosys.Finance.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class Commitments : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "asset_maintenance",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    tenant_id = table.Column<Guid>(type: "uuid", nullable: false),
                    company_id = table.Column<Guid>(type: "uuid", nullable: false),
                    asset_id = table.Column<Guid>(type: "uuid", nullable: false),
                    journal_id = table.Column<Guid>(type: "uuid", nullable: false),
                    date = table.Column<DateOnly>(type: "date", nullable: false),
                    amount = table.Column<decimal>(type: "numeric(19,4)", precision: 19, scale: 4, nullable: false),
                    source = table.Column<string>(type: "character varying(50)", maxLength: 50, nullable: false),
                    reference = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false),
                    work_order = table.Column<string>(type: "character varying(60)", maxLength: 60, nullable: true),
                    created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_asset_maintenance", x => x.id);
                    table.CheckConstraint("ck_asset_maintenance_amount", "amount > 0");
                    table.ForeignKey(
                        name: "fk_asset_maintenance_fixed_assets_asset_id",
                        column: x => x.asset_id,
                        principalTable: "fixed_assets",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_asset_maintenance_journal_entries_journal_id",
                        column: x => x.journal_id,
                        principalTable: "journal_entries",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "commitments",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    tenant_id = table.Column<Guid>(type: "uuid", nullable: false),
                    company_id = table.Column<Guid>(type: "uuid", nullable: false),
                    kind = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                    source = table.Column<string>(type: "character varying(50)", maxLength: 50, nullable: false),
                    number = table.Column<string>(type: "character varying(60)", maxLength: 60, nullable: false),
                    party_id = table.Column<Guid>(type: "uuid", nullable: false),
                    date = table.Column<DateOnly>(type: "date", nullable: false),
                    currency_code = table.Column<string>(type: "character(3)", fixedLength: true, maxLength: 3, nullable: false),
                    exchange_rate = table.Column<decimal>(type: "numeric(18,8)", precision: 18, scale: 8, nullable: false),
                    description = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: true),
                    status = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                    revision = table.Column<int>(type: "integer", nullable: false),
                    lines = table.Column<string>(type: "jsonb", nullable: false),
                    total = table.Column<decimal>(type: "numeric(19,4)", precision: 19, scale: 4, nullable: false),
                    created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    updated_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    status_reason = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: true),
                    xmin = table.Column<uint>(type: "xid", rowVersion: true, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_commitments", x => x.id);
                    table.ForeignKey(
                        name: "fk_commitments_companies_company_id",
                        column: x => x.company_id,
                        principalTable: "companies",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_commitments_parties_party_id",
                        column: x => x.party_id,
                        principalTable: "parties",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "commitment_consumptions",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    tenant_id = table.Column<Guid>(type: "uuid", nullable: false),
                    company_id = table.Column<Guid>(type: "uuid", nullable: false),
                    commitment_id = table.Column<Guid>(type: "uuid", nullable: false),
                    date = table.Column<DateOnly>(type: "date", nullable: false),
                    amount = table.Column<decimal>(type: "numeric(19,4)", precision: 19, scale: 4, nullable: false),
                    trade_document_id = table.Column<Guid>(type: "uuid", nullable: true),
                    journal_id = table.Column<Guid>(type: "uuid", nullable: true),
                    created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_commitment_consumptions", x => x.id);
                    table.CheckConstraint("ck_commitment_consumptions_one_source", "(trade_document_id IS NULL) <> (journal_id IS NULL) AND amount > 0");
                    table.ForeignKey(
                        name: "fk_commitment_consumptions_commitments_commitment_id",
                        column: x => x.commitment_id,
                        principalTable: "commitments",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_commitment_consumptions_journal_entries_journal_id",
                        column: x => x.journal_id,
                        principalTable: "journal_entries",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_commitment_consumptions_trade_documents_trade_document_id",
                        column: x => x.trade_document_id,
                        principalTable: "trade_documents",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "ix_asset_maintenance_asset_id",
                table: "asset_maintenance",
                column: "asset_id");

            migrationBuilder.CreateIndex(
                name: "ix_asset_maintenance_journal_id",
                table: "asset_maintenance",
                column: "journal_id");

            migrationBuilder.CreateIndex(
                name: "ix_asset_maintenance_tenant_id_company_id_asset_id_date",
                table: "asset_maintenance",
                columns: new[] { "tenant_id", "company_id", "asset_id", "date" });

            migrationBuilder.CreateIndex(
                name: "ix_commitment_consumptions_commitment_id",
                table: "commitment_consumptions",
                column: "commitment_id");

            migrationBuilder.CreateIndex(
                name: "ix_commitment_consumptions_journal_id",
                table: "commitment_consumptions",
                column: "journal_id");

            migrationBuilder.CreateIndex(
                name: "ix_commitment_consumptions_tenant_id_commitment_id",
                table: "commitment_consumptions",
                columns: new[] { "tenant_id", "commitment_id" });

            migrationBuilder.CreateIndex(
                name: "ix_commitment_consumptions_trade_document_id",
                table: "commitment_consumptions",
                column: "trade_document_id");

            migrationBuilder.CreateIndex(
                name: "ix_commitments_company_id",
                table: "commitments",
                column: "company_id");

            migrationBuilder.CreateIndex(
                name: "ix_commitments_party_id",
                table: "commitments",
                column: "party_id");

            migrationBuilder.CreateIndex(
                name: "ix_commitments_tenant_id_company_id_kind_source_number",
                table: "commitments",
                columns: new[] { "tenant_id", "company_id", "kind", "source", "number" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ix_commitments_tenant_id_company_id_kind_status",
                table: "commitments",
                columns: new[] { "tenant_id", "company_id", "kind", "status" });

            migrationBuilder.EnableTenantIsolation("commitments", "commitment_consumptions", "asset_maintenance");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DisableTenantIsolation("commitments", "commitment_consumptions", "asset_maintenance");

            migrationBuilder.DropTable(
                name: "asset_maintenance");

            migrationBuilder.DropTable(
                name: "commitment_consumptions");

            migrationBuilder.DropTable(
                name: "commitments");
        }
    }
}
