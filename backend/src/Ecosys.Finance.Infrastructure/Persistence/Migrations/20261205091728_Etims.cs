using Ecosys.Finance.Infrastructure.Persistence;
using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Ecosys.Finance.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class Etims : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<long>(
                name: "etims_invoice_number",
                table: "trade_documents",
                type: "bigint",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "etims_receipt_number",
                table: "trade_documents",
                type: "character varying(100)",
                maxLength: 100,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "etims_signature",
                table: "trade_documents",
                type: "character varying(500)",
                maxLength: 500,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "etims_status",
                table: "trade_documents",
                type: "character varying(20)",
                maxLength: 20,
                nullable: false,
                defaultValue: "");

            migrationBuilder.CreateTable(
                name: "etims_settings",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    tenant_id = table.Column<Guid>(type: "uuid", nullable: false),
                    company_id = table.Column<Guid>(type: "uuid", nullable: false),
                    enabled = table.Column<bool>(type: "boolean", nullable: false),
                    branch_id = table.Column<string>(type: "character varying(10)", maxLength: 10, nullable: false),
                    device_serial = table.Column<string>(type: "character varying(50)", maxLength: 50, nullable: true),
                    next_invoice_number = table.Column<long>(type: "bigint", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_etims_settings", x => x.id);
                    table.ForeignKey(
                        name: "fk_etims_settings_companies_company_id",
                        column: x => x.company_id,
                        principalTable: "companies",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "etims_submissions",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    tenant_id = table.Column<Guid>(type: "uuid", nullable: false),
                    company_id = table.Column<Guid>(type: "uuid", nullable: false),
                    document_id = table.Column<Guid>(type: "uuid", nullable: false),
                    invoice_number = table.Column<long>(type: "bigint", nullable: false),
                    status = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                    request_payload = table.Column<string>(type: "jsonb", nullable: false),
                    response_payload = table.Column<string>(type: "text", nullable: true),
                    attempts = table.Column<int>(type: "integer", nullable: false),
                    next_attempt_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    last_error = table.Column<string>(type: "character varying(1000)", maxLength: 1000, nullable: true),
                    receipt_number = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: true),
                    signature = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: true),
                    created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    completed_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    xmin = table.Column<uint>(type: "xid", rowVersion: true, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_etims_submissions", x => x.id);
                    table.ForeignKey(
                        name: "fk_etims_submissions_companies_company_id",
                        column: x => x.company_id,
                        principalTable: "companies",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_etims_submissions_trade_documents_document_id",
                        column: x => x.document_id,
                        principalTable: "trade_documents",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "job_tenants",
                columns: table => new
                {
                    job = table.Column<string>(type: "character varying(30)", maxLength: 30, nullable: false),
                    tenant_id = table.Column<Guid>(type: "uuid", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_job_tenants", x => new { x.job, x.tenant_id });
                });

            migrationBuilder.CreateIndex(
                name: "ix_etims_settings_company_id",
                table: "etims_settings",
                column: "company_id");

            migrationBuilder.CreateIndex(
                name: "ix_etims_settings_tenant_id_company_id",
                table: "etims_settings",
                columns: new[] { "tenant_id", "company_id" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ix_etims_submissions_company_id",
                table: "etims_submissions",
                column: "company_id");

            migrationBuilder.CreateIndex(
                name: "ix_etims_submissions_document_id",
                table: "etims_submissions",
                column: "document_id");

            migrationBuilder.CreateIndex(
                name: "ix_etims_submissions_status_next_attempt_at",
                table: "etims_submissions",
                columns: new[] { "status", "next_attempt_at" });

            migrationBuilder.CreateIndex(
                name: "ix_etims_submissions_tenant_id_company_id_invoice_number",
                table: "etims_submissions",
                columns: new[] { "tenant_id", "company_id", "invoice_number" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ix_etims_submissions_tenant_id_document_id",
                table: "etims_submissions",
                columns: new[] { "tenant_id", "document_id" },
                unique: true);

            migrationBuilder.EnableTenantIsolation("etims_settings", "etims_submissions");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DisableTenantIsolation("etims_settings", "etims_submissions");

            migrationBuilder.DropTable(
                name: "etims_settings");

            migrationBuilder.DropTable(
                name: "etims_submissions");

            migrationBuilder.DropTable(
                name: "job_tenants");

            migrationBuilder.DropColumn(
                name: "etims_invoice_number",
                table: "trade_documents");

            migrationBuilder.DropColumn(
                name: "etims_receipt_number",
                table: "trade_documents");

            migrationBuilder.DropColumn(
                name: "etims_signature",
                table: "trade_documents");

            migrationBuilder.DropColumn(
                name: "etims_status",
                table: "trade_documents");
        }
    }
}
