using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Kumo.Storage.Sqlite.Migrations
{
    /// <inheritdoc />
    public partial class RawBodyEncoding : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<int>(
                name: "Encoding",
                table: "RawBodies",
                type: "INTEGER",
                nullable: false,
                defaultValue: 0);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "Encoding",
                table: "RawBodies");
        }
    }
}
