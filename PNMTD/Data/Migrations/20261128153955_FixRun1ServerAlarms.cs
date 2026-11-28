using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace PNMTD.Data.Migrations
{
    /// <inheritdoc />
    public partial class FixRun1ServerAlarms : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "AlarmSettings",
                table: "agents",
                type: "jsonb",
                nullable: true);

            // fix-run1 custom: the seven event switches become the conditions (docs/fix-run1-plan.md §5.3): "on" is Failure, as it
            // paged before, and the login warnings start off. Then the switches go.
            migrationBuilder.Sql("""
                UPDATE agents SET "AlarmSettings" = jsonb_build_object(
                    'failedLogins', CASE WHEN "FailedLoginEvents" THEN 'Failure' ELSE 'Off' END,
                    'failedLoginThreshold', "FailedLoginThreshold",
                    'criticalEntries', CASE WHEN "CriticalEvents" THEN 'Failure' ELSE 'Off' END,
                    'keyAdded', CASE WHEN "KeyAddedEvents" THEN 'Failure' ELSE 'Off' END,
                    'securityUpdates', CASE WHEN "SecurityUpdateEvents" THEN 'Failure' ELSE 'Off' END,
                    'securityUpdateDays', "SecurityUpdateDays",
                    'adminLogins', "AdminLoginEvents",
                    'logins', jsonb_build_object('level', 'Off', 'successful', true, 'failed', true, 'kinds', jsonb_build_array('Remote', 'Console'),
                        'adminsOnly', false, 'exceptAccounts', jsonb_build_array(), 'exceptNetworks', jsonb_build_array()));
                """);

            migrationBuilder.DropColumn(
                name: "AdminLoginEvents",
                table: "agents");

            migrationBuilder.DropColumn(
                name: "CriticalEvents",
                table: "agents");

            migrationBuilder.DropColumn(
                name: "FailedLoginEvents",
                table: "agents");

            migrationBuilder.DropColumn(
                name: "FailedLoginThreshold",
                table: "agents");

            migrationBuilder.DropColumn(
                name: "KeyAddedEvents",
                table: "agents");

            migrationBuilder.DropColumn(
                name: "SecurityUpdateDays",
                table: "agents");

            migrationBuilder.DropColumn(
                name: "SecurityUpdateEvents",
                table: "agents");

            migrationBuilder.CreateTable(
                name: "agent_setting_defaults",
                columns: table => new
                {
                    Platform = table.Column<int>(type: "integer", nullable: false),
                    AlarmSettings = table.Column<string>(type: "jsonb", nullable: false),
                    OsUpdatesEnabled = table.Column<bool>(type: "boolean", nullable: false),
                    HighRiskEvents = table.Column<bool>(type: "boolean", nullable: false),
                    UpdateFailedEvents = table.Column<bool>(type: "boolean", nullable: false),
                    ChangedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    ChangedByName = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_agent_setting_defaults", x => x.Platform);
                });

            migrationBuilder.CreateTable(
                name: "sensor_alarms",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    SensorId = table.Column<Guid>(type: "uuid", nullable: false),
                    Kind = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: false),
                    Key = table.Column<string>(type: "character varying(300)", maxLength: 300, nullable: false),
                    Level = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    Code = table.Column<int>(type: "integer", nullable: false),
                    Message = table.Column<string>(type: "character varying(1000)", maxLength: 1000, nullable: false),
                    RaisedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    LastSeenAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    Count = table.Column<int>(type: "integer", nullable: false),
                    EndedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    EndedBy = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: true),
                    AcknowledgedById = table.Column<Guid>(type: "uuid", nullable: true),
                    AcknowledgedByName = table.Column<string>(type: "character varying(300)", maxLength: 300, nullable: true),
                    Note = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_sensor_alarms", x => x.Id);
                    table.ForeignKey(
                        name: "FK_sensor_alarms_sensors_SensorId",
                        column: x => x.SensorId,
                        principalTable: "sensors",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            // fix-run1 custom: the defaults for servers that join (docs/fix-run1-plan.md §5.7), those of §5.3 for both platforms.
            migrationBuilder.Sql("""
                INSERT INTO agent_setting_defaults ("Platform", "AlarmSettings", "OsUpdatesEnabled", "HighRiskEvents", "UpdateFailedEvents") VALUES
                (0, '{"failedLogins":"Warning","failedLoginThreshold":10,"criticalEntries":"Off","keyAdded":"Failure","securityUpdates":"Off","securityUpdateDays":7,"adminLogins":true,"logins":{"level":"Off","successful":true,"failed":true,"kinds":["Remote","Console"],"adminsOnly":false,"exceptAccounts":[],"exceptNetworks":[]}}', true, true, true),
                (1, '{"failedLogins":"Warning","failedLoginThreshold":10,"criticalEntries":"Off","keyAdded":"Failure","securityUpdates":"Off","securityUpdateDays":7,"adminLogins":true,"logins":{"level":"Off","successful":true,"failed":true,"kinds":["Remote","Console"],"adminsOnly":false,"exceptAccounts":[],"exceptNetworks":[]}}', true, true, true);
                """);

            migrationBuilder.CreateIndex(
                name: "IX_sensor_alarms_EndedAt",
                table: "sensor_alarms",
                column: "EndedAt");

            migrationBuilder.CreateIndex(
                name: "IX_sensor_alarms_SensorId_EndedAt",
                table: "sensor_alarms",
                columns: new[] { "SensorId", "EndedAt" });

            migrationBuilder.CreateIndex(
                name: "IX_sensor_alarms_SensorId_Kind_Key",
                table: "sensor_alarms",
                columns: new[] { "SensorId", "Kind", "Key" },
                unique: true,
                filter: "\"EndedAt\" IS NULL");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "agent_setting_defaults");

            migrationBuilder.DropTable(
                name: "sensor_alarms");

            migrationBuilder.AddColumn<bool>(
                name: "AdminLoginEvents",
                table: "agents",
                type: "boolean",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<bool>(
                name: "CriticalEvents",
                table: "agents",
                type: "boolean",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<bool>(
                name: "FailedLoginEvents",
                table: "agents",
                type: "boolean",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<int>(
                name: "FailedLoginThreshold",
                table: "agents",
                type: "integer",
                nullable: false,
                defaultValue: 0);

            migrationBuilder.AddColumn<bool>(
                name: "KeyAddedEvents",
                table: "agents",
                type: "boolean",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<int>(
                name: "SecurityUpdateDays",
                table: "agents",
                type: "integer",
                nullable: false,
                defaultValue: 0);

            migrationBuilder.AddColumn<bool>(
                name: "SecurityUpdateEvents",
                table: "agents",
                type: "boolean",
                nullable: false,
                defaultValue: false);

            // fix-run1 custom: back to the switches; a condition that is raised at all (Warning or Failure) is "on".
            migrationBuilder.Sql("""
                UPDATE agents SET
                    "AdminLoginEvents" = COALESCE(("AlarmSettings"->>'adminLogins')::boolean, true),
                    "FailedLoginEvents" = COALESCE("AlarmSettings"->>'failedLogins', 'Warning') <> 'Off',
                    "FailedLoginThreshold" = COALESCE(("AlarmSettings"->>'failedLoginThreshold')::integer, 10),
                    "CriticalEvents" = COALESCE("AlarmSettings"->>'criticalEntries', 'Off') <> 'Off',
                    "KeyAddedEvents" = COALESCE("AlarmSettings"->>'keyAdded', 'Failure') <> 'Off',
                    "SecurityUpdateEvents" = COALESCE("AlarmSettings"->>'securityUpdates', 'Off') <> 'Off',
                    "SecurityUpdateDays" = COALESCE(("AlarmSettings"->>'securityUpdateDays')::integer, 7);
                """);

            migrationBuilder.DropColumn(
                name: "AlarmSettings",
                table: "agents");
        }
    }
}
