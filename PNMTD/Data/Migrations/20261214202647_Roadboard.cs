using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace PNMTD.Data.Migrations
{
    /// <summary>
    /// docs/roadboard-plan.md §13: the roadboard, PNMT on the phone at /pnmt-road/: its configuration (one row; no row reads as the default,
    /// switched off), the devices people connect with a one-time link (with their app lock), the links, and the status line (one row). New
    /// tables only; a person's devices and links go with them.
    /// </summary>
    public partial class Roadboard : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "roadboard_config",
                columns: table => new
                {
                    Id = table.Column<int>(type: "integer", nullable: false),
                    Document = table.Column<string>(type: "jsonb", nullable: false),
                    Revision = table.Column<int>(type: "integer", nullable: false),
                    UpdatedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    UpdatedBy = table.Column<Guid>(type: "uuid", nullable: true),
                    UpdatedByName = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_roadboard_config", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "roadboard_devices",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    UserId = table.Column<Guid>(type: "uuid", nullable: false),
                    Name = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: false),
                    SecretHash = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    ConnectedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    ConnectedFromAddress = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: true),
                    ConnectedAgent = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: true),
                    ConnectedByDeviceId = table.Column<Guid>(type: "uuid", nullable: true),
                    LastSeenAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    LastSeenAddress = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: true),
                    LastSeenAgent = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: true),
                    CookieRenewedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    LockKind = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                    LockPinHash = table.Column<string>(type: "text", nullable: true),
                    LockCredentialId = table.Column<byte[]>(type: "bytea", nullable: true),
                    LockPublicKey = table.Column<byte[]>(type: "bytea", nullable: true),
                    LockSignCount = table.Column<long>(type: "bigint", nullable: false),
                    LockAfterMinutes = table.Column<int>(type: "integer", nullable: false),
                    LockFailures = table.Column<int>(type: "integer", nullable: false),
                    LockBlockedUntil = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    UnlockHash = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: true),
                    UnlockUntil = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    LockChallenge = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: true),
                    LockChallengeUntil = table.Column<DateTime>(type: "timestamp with time zone", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_roadboard_devices", x => x.Id);
                    table.ForeignKey(
                        name: "FK_roadboard_devices_users_UserId",
                        column: x => x.UserId,
                        principalTable: "users",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "roadboard_links",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    UserId = table.Column<Guid>(type: "uuid", nullable: false),
                    CodeHash = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    CreatedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    ExpiresAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    CreatedByDeviceId = table.Column<Guid>(type: "uuid", nullable: true),
                    UsedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    UsedByDeviceId = table.Column<Guid>(type: "uuid", nullable: true),
                    WithdrawnAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_roadboard_links", x => x.Id);
                    table.ForeignKey(
                        name: "FK_roadboard_links_users_UserId",
                        column: x => x.UserId,
                        principalTable: "users",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "roadboard_status",
                columns: table => new
                {
                    Id = table.Column<int>(type: "integer", nullable: false),
                    Text = table.Column<string>(type: "character varying(300)", maxLength: 300, nullable: true),
                    Kind = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                    Until = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    Source = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                    SetAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    SetBy = table.Column<Guid>(type: "uuid", nullable: true),
                    SetByName = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: true),
                    DecisionId = table.Column<long>(type: "bigint", nullable: true),
                    CaseId = table.Column<Guid>(type: "uuid", nullable: true),
                    ApprovedById = table.Column<Guid>(type: "uuid", nullable: true),
                    ApprovedByName = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_roadboard_status", x => x.Id);
                });

            migrationBuilder.CreateIndex(
                name: "IX_roadboard_devices_SecretHash",
                table: "roadboard_devices",
                column: "SecretHash",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_roadboard_devices_UserId",
                table: "roadboard_devices",
                column: "UserId");

            migrationBuilder.CreateIndex(
                name: "IX_roadboard_links_CodeHash",
                table: "roadboard_links",
                column: "CodeHash",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_roadboard_links_UserId",
                table: "roadboard_links",
                column: "UserId");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "roadboard_config");

            migrationBuilder.DropTable(
                name: "roadboard_devices");

            migrationBuilder.DropTable(
                name: "roadboard_links");

            migrationBuilder.DropTable(
                name: "roadboard_status");
        }
    }
}
