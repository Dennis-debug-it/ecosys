using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Ecosys.Finance.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class ApprovalLimitRoles : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "ix_approval_limits_tenant_id_company_id_document_type_user_id",
                table: "approval_limits");

            migrationBuilder.AlterColumn<string>(
                name: "user_id",
                table: "approval_limits",
                type: "character varying(100)",
                maxLength: 100,
                nullable: true,
                oldClrType: typeof(string),
                oldType: "character varying(100)",
                oldMaxLength: 100);

            migrationBuilder.AddColumn<string>(
                name: "role",
                table: "approval_limits",
                type: "character varying(100)",
                maxLength: 100,
                nullable: true);

            migrationBuilder.CreateIndex(
                name: "ix_approval_limits_tenant_id_company_id_document_type_role",
                table: "approval_limits",
                columns: new[] { "tenant_id", "company_id", "document_type", "role" },
                unique: true,
                filter: "role IS NOT NULL");

            migrationBuilder.CreateIndex(
                name: "ix_approval_limits_tenant_id_company_id_document_type_user_id",
                table: "approval_limits",
                columns: new[] { "tenant_id", "company_id", "document_type", "user_id" },
                unique: true,
                filter: "user_id IS NOT NULL");

            migrationBuilder.AddCheckConstraint(
                name: "ck_approval_limits_user_or_role",
                table: "approval_limits",
                sql: "(user_id IS NULL) <> (role IS NULL)");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "ix_approval_limits_tenant_id_company_id_document_type_role",
                table: "approval_limits");

            migrationBuilder.DropIndex(
                name: "ix_approval_limits_tenant_id_company_id_document_type_user_id",
                table: "approval_limits");

            migrationBuilder.DropCheckConstraint(
                name: "ck_approval_limits_user_or_role",
                table: "approval_limits");

            migrationBuilder.DropColumn(
                name: "role",
                table: "approval_limits");

            migrationBuilder.AlterColumn<string>(
                name: "user_id",
                table: "approval_limits",
                type: "character varying(100)",
                maxLength: 100,
                nullable: false,
                defaultValue: "",
                oldClrType: typeof(string),
                oldType: "character varying(100)",
                oldMaxLength: 100,
                oldNullable: true);

            migrationBuilder.CreateIndex(
                name: "ix_approval_limits_tenant_id_company_id_document_type_user_id",
                table: "approval_limits",
                columns: new[] { "tenant_id", "company_id", "document_type", "user_id" },
                unique: true);
        }
    }
}
