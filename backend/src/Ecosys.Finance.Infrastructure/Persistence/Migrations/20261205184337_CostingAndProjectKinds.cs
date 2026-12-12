using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Ecosys.Finance.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class CostingAndProjectKinds : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<decimal>(
                name: "estimated_total_cost",
                table: "dimensions",
                type: "numeric(19,4)",
                precision: 19,
                scale: 4,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "project_kind",
                table: "dimensions",
                type: "character varying(20)",
                maxLength: 20,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "cost_type",
                table: "accounts",
                type: "character varying(20)",
                maxLength: 20,
                nullable: true);

            // Existing projects are plain projects.
            migrationBuilder.Sql("UPDATE dimensions SET project_kind = 'Project' WHERE type = 'Project' AND project_kind IS NULL;");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "estimated_total_cost",
                table: "dimensions");

            migrationBuilder.DropColumn(
                name: "project_kind",
                table: "dimensions");

            migrationBuilder.DropColumn(
                name: "cost_type",
                table: "accounts");
        }
    }
}
