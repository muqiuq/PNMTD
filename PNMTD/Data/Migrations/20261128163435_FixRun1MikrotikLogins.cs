using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace PNMTD.Data.Migrations
{
    /// <inheritdoc />
    public partial class FixRun1MikrotikLogins : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<int>(
                name: "LastPollMilliseconds",
                table: "mikrotik_routers",
                type: "integer",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "LoginAlarms",
                table: "mikrotik_routers",
                type: "jsonb",
                nullable: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "LastPollMilliseconds",
                table: "mikrotik_routers");

            migrationBuilder.DropColumn(
                name: "LoginAlarms",
                table: "mikrotik_routers");
        }
    }
}
