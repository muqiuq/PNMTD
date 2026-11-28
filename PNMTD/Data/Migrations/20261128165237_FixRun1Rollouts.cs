using System;
using System.Collections.Generic;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace PNMTD.Data.Migrations
{
    /// <inheritdoc />
    public partial class FixRun1Rollouts : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "rollout_presets",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    Kind = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    Name = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                    Options = table.Column<string>(type: "jsonb", nullable: false),
                    IsDefault = table.Column<bool>(type: "boolean", nullable: false),
                    ChangedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    ChangedByName = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_rollout_presets", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "rollouts",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    Kind = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    Name = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                    Options = table.Column<string>(type: "jsonb", nullable: false),
                    Servers = table.Column<string>(type: "jsonb", nullable: false),
                    State = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    StateAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    StartAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    StartedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    EndedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    ResumedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    WindowsVersion = table.Column<string>(type: "character varying(50)", maxLength: 50, nullable: true),
                    LinuxVersion = table.Column<string>(type: "character varying(50)", maxLength: 50, nullable: true),
                    Mode = table.Column<int>(type: "integer", nullable: true),
                    Total = table.Column<int>(type: "integer", nullable: false),
                    DoneCount = table.Column<int>(type: "integer", nullable: false),
                    FailedCount = table.Column<int>(type: "integer", nullable: false),
                    SkippedCount = table.Column<int>(type: "integer", nullable: false),
                    NeedsPerson = table.Column<bool>(type: "boolean", nullable: false),
                    Reason = table.Column<string>(type: "character varying(1000)", maxLength: 1000, nullable: true),
                    CreatedById = table.Column<Guid>(type: "uuid", nullable: true),
                    CreatedByName = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                    CreatedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_rollouts", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "rollout_log",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    RolloutId = table.Column<Guid>(type: "uuid", nullable: false),
                    At = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    Kind = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    Message = table.Column<string>(type: "character varying(2000)", maxLength: 2000, nullable: false),
                    SensorId = table.Column<Guid>(type: "uuid", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_rollout_log", x => x.Id);
                    table.ForeignKey(
                        name: "FK_rollout_log_rollouts_RolloutId",
                        column: x => x.RolloutId,
                        principalTable: "rollouts",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "rollout_targets",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    RolloutId = table.Column<Guid>(type: "uuid", nullable: false),
                    SensorId = table.Column<Guid>(type: "uuid", nullable: false),
                    Name = table.Column<string>(type: "character varying(400)", maxLength: 400, nullable: false),
                    Platform = table.Column<int>(type: "integer", nullable: false),
                    Wave = table.Column<int>(type: "integer", nullable: false),
                    Position = table.Column<int>(type: "integer", nullable: false),
                    State = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    StateAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    Reason = table.Column<string>(type: "character varying(1000)", maxLength: 1000, nullable: true),
                    Failure = table.Column<bool>(type: "boolean", nullable: false),
                    Retried = table.Column<bool>(type: "boolean", nullable: false),
                    OfflineSince = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    StartedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    BackAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    StableFrom = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    StableAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    RebootRequestedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    RebootAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    RebootText = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: true),
                    RebootedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    EndedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    QuietUntil = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    StateBefore = table.Column<int>(type: "integer", nullable: true),
                    FromVersion = table.Column<string>(type: "character varying(50)", maxLength: 50, nullable: true),
                    ToVersion = table.Column<string>(type: "character varying(50)", maxLength: 50, nullable: true),
                    UpdateId = table.Column<Guid>(type: "uuid", nullable: true),
                    ListsRunId = table.Column<Guid>(type: "uuid", nullable: true),
                    RunId = table.Column<Guid>(type: "uuid", nullable: true),
                    Outcome = table.Column<int>(type: "integer", nullable: true),
                    Packages = table.Column<int>(type: "integer", nullable: true),
                    Removals = table.Column<List<string>>(type: "text[]", nullable: false),
                    RemovalsHash = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: true),
                    ServicesBefore = table.Column<List<string>>(type: "text[]", nullable: false),
                    DiagnosticRuns = table.Column<List<Guid>>(type: "uuid[]", nullable: false),
                    DiagnosticsStartedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    Rebooted = table.Column<bool>(type: "boolean", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_rollout_targets", x => x.Id);
                    table.ForeignKey(
                        name: "FK_rollout_targets_rollouts_RolloutId",
                        column: x => x.RolloutId,
                        principalTable: "rollouts",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "FK_rollout_targets_sensors_SensorId",
                        column: x => x.SensorId,
                        principalTable: "sensors",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "IX_rollout_log_RolloutId_At",
                table: "rollout_log",
                columns: new[] { "RolloutId", "At" });

            migrationBuilder.CreateIndex(
                name: "IX_rollout_presets_Kind_Name",
                table: "rollout_presets",
                columns: new[] { "Kind", "Name" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_rollout_targets_QuietUntil",
                table: "rollout_targets",
                column: "QuietUntil");

            migrationBuilder.CreateIndex(
                name: "IX_rollout_targets_RolloutId_Wave_Position",
                table: "rollout_targets",
                columns: new[] { "RolloutId", "Wave", "Position" });

            migrationBuilder.CreateIndex(
                name: "IX_rollout_targets_SensorId_State",
                table: "rollout_targets",
                columns: new[] { "SensorId", "State" });

            migrationBuilder.CreateIndex(
                name: "IX_rollouts_State_CreatedAt",
                table: "rollouts",
                columns: new[] { "State", "CreatedAt" });

            // fix-run1 custom: each kind's Default preset (docs/fix-run1-plan.md §8.4.1, the defaults of §14.2), RolloutOptions.Defaults as
            // RolloutRules.ForKind bounds them; the single server's Update button uses the agent updates' (§8.3).
            migrationBuilder.Sql("""
                INSERT INTO rollout_presets ("Id", "Kind", "Name", "Options", "IsDefault", "ChangedAt", "ChangedByName") VALUES
                ('5e1f0a00-0000-4000-8000-00000000a001', 'AgentUpdate', 'Default', '{"order":"LeastImportantFirst","canary":1,"waveSize":5,"wavePercent":false,"concurrency":2,"pauseMinutes":10,"backMinutes":5,"stableMinutes":10,"stateCheck":true,"servicesCheck":false,"diagnosticsCheck":false,"reboot":"Never","onlyWhenNeeded":false,"checksAfterReboot":true,"warningsFail":false,"stopAfter":1,"stopAfterPercent":false,"onFailure":"Pause","offline":"WaitUntilEnd","offlineHours":4,"retry":false,"quiet":true,"quietMinutes":30,"report":true,"mode":"Upgrade","listsFirst":false,"includeRemovals":false}', true, now(), NULL),
                ('5e1f0a00-0000-4000-8000-00000000a002', 'OsUpdate', 'Default', '{"order":"LeastImportantFirst","canary":1,"waveSize":5,"wavePercent":false,"concurrency":2,"pauseMinutes":10,"backMinutes":60,"stableMinutes":10,"stateCheck":true,"servicesCheck":true,"diagnosticsCheck":false,"reboot":"NextAllowed","onlyWhenNeeded":true,"checksAfterReboot":true,"warningsFail":false,"stopAfter":1,"stopAfterPercent":false,"onFailure":"Pause","offline":"WaitUntilEnd","offlineHours":4,"retry":false,"quiet":true,"quietMinutes":120,"report":true,"mode":"Upgrade","listsFirst":true,"includeRemovals":false}', true, now(), NULL);
                """);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "rollout_log");

            migrationBuilder.DropTable(
                name: "rollout_presets");

            migrationBuilder.DropTable(
                name: "rollout_targets");

            migrationBuilder.DropTable(
                name: "rollouts");
        }
    }
}
