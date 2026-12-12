using Ecosys.Finance.Infrastructure.Persistence;
using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Ecosys.Finance.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class ApprovalDelegations : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "approval_delegations",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    tenant_id = table.Column<Guid>(type: "uuid", nullable: false),
                    company_id = table.Column<Guid>(type: "uuid", nullable: false),
                    delegator_id = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false),
                    delegate_id = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false),
                    document_types = table.Column<string>(type: "jsonb", nullable: false),
                    starts_on = table.Column<DateOnly>(type: "date", nullable: false),
                    ends_on = table.Column<DateOnly>(type: "date", nullable: false),
                    reason = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: true),
                    created_by = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false),
                    created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    revoked_by = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: true),
                    revoked_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_approval_delegations", x => x.id);
                    table.CheckConstraint("ck_approval_delegations_dates", "ends_on >= starts_on AND lower(delegator_id) <> lower(delegate_id)");
                    table.ForeignKey(
                        name: "fk_approval_delegations_companies_company_id",
                        column: x => x.company_id,
                        principalTable: "companies",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "delegated_approvals",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    tenant_id = table.Column<Guid>(type: "uuid", nullable: false),
                    company_id = table.Column<Guid>(type: "uuid", nullable: false),
                    delegation_id = table.Column<Guid>(type: "uuid", nullable: false),
                    document_type = table.Column<string>(type: "character varying(30)", maxLength: 30, nullable: false),
                    document_id = table.Column<Guid>(type: "uuid", nullable: true),
                    amount = table.Column<decimal>(type: "numeric", nullable: false),
                    approved_by = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false),
                    on_behalf_of = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false),
                    approved_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_delegated_approvals", x => x.id);
                    table.ForeignKey(
                        name: "fk_delegated_approvals_approval_delegations_delegation_id",
                        column: x => x.delegation_id,
                        principalTable: "approval_delegations",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateIndex(
                name: "ix_approval_delegations_company_id",
                table: "approval_delegations",
                column: "company_id");

            migrationBuilder.CreateIndex(
                name: "ix_approval_delegations_tenant_id_company_id_delegate_id_ends_",
                table: "approval_delegations",
                columns: new[] { "tenant_id", "company_id", "delegate_id", "ends_on" });

            migrationBuilder.CreateIndex(
                name: "ix_delegated_approvals_delegation_id",
                table: "delegated_approvals",
                column: "delegation_id");

            migrationBuilder.CreateIndex(
                name: "ix_delegated_approvals_tenant_id_company_id_delegation_id",
                table: "delegated_approvals",
                columns: new[] { "tenant_id", "company_id", "delegation_id" });

            migrationBuilder.EnableTenantIsolation("approval_delegations", "delegated_approvals");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DisableTenantIsolation("approval_delegations", "delegated_approvals");

            migrationBuilder.DropTable(
                name: "delegated_approvals");

            migrationBuilder.DropTable(
                name: "approval_delegations");
        }
    }
}
