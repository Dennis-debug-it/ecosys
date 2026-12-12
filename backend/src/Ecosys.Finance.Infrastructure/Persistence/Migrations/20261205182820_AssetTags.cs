using System.Collections.Generic;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Ecosys.Finance.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AssetTags : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "tag_number",
                table: "fixed_assets",
                type: "character varying(50)",
                maxLength: 50,
                nullable: true);

            migrationBuilder.AddColumn<List<string>>(
                name: "tags",
                table: "fixed_assets",
                type: "text[]",
                nullable: false,
                defaultValueSql: "'{}'");

            migrationBuilder.CreateIndex(
                name: "ix_fixed_assets_company_id_tag_number",
                table: "fixed_assets",
                columns: new[] { "company_id", "tag_number" },
                unique: true,
                filter: "tag_number IS NOT NULL");

            migrationBuilder.CreateIndex(
                name: "ix_fixed_assets_tags",
                table: "fixed_assets",
                column: "tags")
                .Annotation("Npgsql:IndexMethod", "gin");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "ix_fixed_assets_company_id_tag_number",
                table: "fixed_assets");

            migrationBuilder.DropIndex(
                name: "ix_fixed_assets_tags",
                table: "fixed_assets");

            migrationBuilder.DropColumn(
                name: "tag_number",
                table: "fixed_assets");

            migrationBuilder.DropColumn(
                name: "tags",
                table: "fixed_assets");
        }
    }
}
