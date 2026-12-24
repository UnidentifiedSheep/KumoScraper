using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Kumo.Storage.Sqlite.Migrations
{
    /// <inheritdoc />
    public partial class QueueDepthAndDefinition : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "IX_Requests_RunId_Site_Status_Priority_Id",
                table: "Requests");

            migrationBuilder.AddColumn<string>(
                name: "Definition",
                table: "Runs",
                type: "TEXT",
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "Depth",
                table: "Requests",
                type: "INTEGER",
                nullable: false,
                defaultValue: 0);

            migrationBuilder.AddColumn<string>(
                name: "PageType",
                table: "Requests",
                type: "TEXT",
                nullable: false,
                defaultValue: "");

            migrationBuilder.CreateIndex(
                name: "IX_Requests_RunId_Site_Status_Priority_Depth_Id",
                table: "Requests",
                columns: new[] { "RunId", "Site", "Status", "Priority", "Depth", "Id" },
                descending: new[] { false, false, false, true, true, false });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "IX_Requests_RunId_Site_Status_Priority_Depth_Id",
                table: "Requests");

            migrationBuilder.DropColumn(
                name: "Definition",
                table: "Runs");

            migrationBuilder.DropColumn(
                name: "Depth",
                table: "Requests");

            migrationBuilder.DropColumn(
                name: "PageType",
                table: "Requests");

            migrationBuilder.CreateIndex(
                name: "IX_Requests_RunId_Site_Status_Priority_Id",
                table: "Requests",
                columns: new[] { "RunId", "Site", "Status", "Priority", "Id" },
                descending: new[] { false, false, false, true, false });
        }
    }
}
