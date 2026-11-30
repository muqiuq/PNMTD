using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace PNMTD.Data.Migrations
{
    /// <inheritdoc />
    public partial class UdpEventMode : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<bool>(
                name: "BootAndDataEvents",
                table: "udp_nodes",
                type: "boolean",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<short>(
                name: "EventMode",
                table: "udp_nodes",
                type: "smallint",
                nullable: false,
                defaultValue: (short)0);

            migrationBuilder.AddColumn<Guid>(
                name: "LastEventId",
                table: "udp_nodes",
                type: "uuid",
                nullable: true);

            migrationBuilder.AddColumn<DateTime>(
                name: "ReportedAt",
                table: "udp_nodes",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "ReportedCode",
                table: "udp_nodes",
                type: "integer",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "ReportedMessage",
                table: "udp_nodes",
                type: "text",
                nullable: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "BootAndDataEvents",
                table: "udp_nodes");

            migrationBuilder.DropColumn(
                name: "EventMode",
                table: "udp_nodes");

            migrationBuilder.DropColumn(
                name: "LastEventId",
                table: "udp_nodes");

            migrationBuilder.DropColumn(
                name: "ReportedAt",
                table: "udp_nodes");

            migrationBuilder.DropColumn(
                name: "ReportedCode",
                table: "udp_nodes");

            migrationBuilder.DropColumn(
                name: "ReportedMessage",
                table: "udp_nodes");
        }
    }
}
