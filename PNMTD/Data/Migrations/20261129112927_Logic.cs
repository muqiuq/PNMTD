using System;
using Microsoft.EntityFrameworkCore.Migrations;
using Npgsql.EntityFrameworkCore.PostgreSQL.Metadata;

#nullable disable

namespace PNMTD.Data.Migrations
{
    /// <inheritdoc />
    public partial class Logic : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<bool>(
                name: "ForVoices",
                table: "lounge_messages",
                type: "boolean",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<Guid>(
                name: "LogicId",
                table: "lounge_messages",
                type: "uuid",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "LogicName",
                table: "lounge_messages",
                type: "character varying(100)",
                maxLength: 100,
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "LogicRunId",
                table: "lounge_messages",
                type: "uuid",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "NoticeKind",
                table: "lounge_messages",
                type: "character varying(20)",
                maxLength: 20,
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "SensorId",
                table: "lounge_messages",
                type: "uuid",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "Title",
                table: "lounge_messages",
                type: "character varying(100)",
                maxLength: 100,
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "LogicRunId",
                table: "board_messages",
                type: "uuid",
                nullable: true);

            migrationBuilder.CreateTable(
                name: "logic_event_origins",
                columns: table => new
                {
                    EventId = table.Column<Guid>(type: "uuid", nullable: false),
                    RunId = table.Column<Guid>(type: "uuid", nullable: false),
                    Chain = table.Column<Guid[]>(type: "uuid[]", nullable: false),
                    CreatedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_logic_event_origins", x => x.EventId);
                });

            migrationBuilder.CreateTable(
                name: "logic_handoffs",
                columns: table => new
                {
                    Id = table.Column<long>(type: "bigint", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    EventId = table.Column<Guid>(type: "uuid", nullable: false),
                    SensorId = table.Column<Guid>(type: "uuid", nullable: false),
                    EventCode = table.Column<int>(type: "integer", nullable: false),
                    EventCreated = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    HandedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    RulesFired = table.Column<short>(type: "smallint", nullable: false),
                    Reached = table.Column<short>(type: "smallint", nullable: false),
                    HandledAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    Outcome = table.Column<int>(type: "integer", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_logic_handoffs", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "logics",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    Name = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false),
                    NormalizedName = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false),
                    Description = table.Column<string>(type: "character varying(1000)", maxLength: 1000, nullable: true),
                    Enabled = table.Column<bool>(type: "boolean", nullable: false),
                    Position = table.Column<int>(type: "integer", nullable: false),
                    Mode = table.Column<int>(type: "integer", nullable: false),
                    Definition = table.Column<string>(type: "jsonb", nullable: false),
                    CreatedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    CreatedById = table.Column<Guid>(type: "uuid", nullable: true),
                    CreatedByName = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: true),
                    UpdatedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    UpdatedById = table.Column<Guid>(type: "uuid", nullable: true),
                    UpdatedByName = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: true),
                    LastRunAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    LastOutcome = table.Column<int>(type: "integer", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_logics", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "logic_references",
                columns: table => new
                {
                    LogicId = table.Column<Guid>(type: "uuid", nullable: false),
                    Kind = table.Column<int>(type: "integer", nullable: false),
                    TargetId = table.Column<Guid>(type: "uuid", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_logic_references", x => new { x.LogicId, x.Kind, x.TargetId });
                    table.ForeignKey(
                        name: "FK_logic_references_logics_LogicId",
                        column: x => x.LogicId,
                        principalTable: "logics",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "logic_runs",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    LogicId = table.Column<Guid>(type: "uuid", nullable: false),
                    LogicName = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false),
                    SensorId = table.Column<Guid>(type: "uuid", nullable: false),
                    HostId = table.Column<Guid>(type: "uuid", nullable: false),
                    EventId = table.Column<Guid>(type: "uuid", nullable: true),
                    EventCode = table.Column<int>(type: "integer", nullable: false),
                    EventMessage = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: true),
                    EventCreated = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    State = table.Column<int>(type: "integer", nullable: false),
                    Detail = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: true),
                    Test = table.Column<bool>(type: "boolean", nullable: false),
                    StartedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    DueAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    EndedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    EndedByEventId = table.Column<Guid>(type: "uuid", nullable: true),
                    Matches = table.Column<int>(type: "integer", nullable: false),
                    EscalationStep = table.Column<short>(type: "smallint", nullable: false),
                    Chain = table.Column<Guid[]>(type: "uuid[]", nullable: false),
                    Steps = table.Column<string>(type: "jsonb", nullable: false),
                    EndSteps = table.Column<string>(type: "jsonb", nullable: false),
                    Definition = table.Column<string>(type: "jsonb", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_logic_runs", x => x.Id);
                    table.ForeignKey(
                        name: "FK_logic_runs_logics_LogicId",
                        column: x => x.LogicId,
                        principalTable: "logics",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "IX_lounge_messages_LogicRunId",
                table: "lounge_messages",
                column: "LogicRunId",
                filter: "\"LogicRunId\" IS NOT NULL");

            migrationBuilder.CreateIndex(
                name: "IX_logic_event_origins_CreatedAt",
                table: "logic_event_origins",
                column: "CreatedAt");

            migrationBuilder.CreateIndex(
                name: "IX_logic_handoffs_EventId",
                table: "logic_handoffs",
                column: "EventId",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_logic_handoffs_HandedAt",
                table: "logic_handoffs",
                column: "HandedAt");

            migrationBuilder.CreateIndex(
                name: "IX_logic_handoffs_pending",
                table: "logic_handoffs",
                column: "Id",
                filter: "\"HandledAt\" IS NULL");

            migrationBuilder.CreateIndex(
                name: "IX_logic_references_Kind_TargetId",
                table: "logic_references",
                columns: new[] { "Kind", "TargetId" });

            migrationBuilder.CreateIndex(
                name: "IX_logic_runs_DueAt",
                table: "logic_runs",
                column: "DueAt",
                filter: "\"DueAt\" IS NOT NULL");

            migrationBuilder.CreateIndex(
                name: "IX_logic_runs_LogicId_EventId",
                table: "logic_runs",
                columns: new[] { "LogicId", "EventId" },
                unique: true,
                filter: "\"EventId\" IS NOT NULL AND NOT \"Test\"");

            migrationBuilder.CreateIndex(
                name: "IX_logic_runs_open",
                table: "logic_runs",
                columns: new[] { "LogicId", "SensorId" },
                unique: true,
                filter: "\"State\" IN (0, 1) AND NOT \"Test\"");

            migrationBuilder.CreateIndex(
                name: "IX_logic_runs_SensorId_StartedAt",
                table: "logic_runs",
                columns: new[] { "SensorId", "StartedAt" });

            migrationBuilder.CreateIndex(
                name: "IX_logic_runs_StartedAt",
                table: "logic_runs",
                column: "StartedAt");

            migrationBuilder.CreateIndex(
                name: "IX_logics_NormalizedName",
                table: "logics",
                column: "NormalizedName",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_logics_Position",
                table: "logics",
                column: "Position");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "logic_event_origins");

            migrationBuilder.DropTable(
                name: "logic_handoffs");

            migrationBuilder.DropTable(
                name: "logic_references");

            migrationBuilder.DropTable(
                name: "logic_runs");

            migrationBuilder.DropTable(
                name: "logics");

            migrationBuilder.DropIndex(
                name: "IX_lounge_messages_LogicRunId",
                table: "lounge_messages");

            migrationBuilder.DropColumn(
                name: "ForVoices",
                table: "lounge_messages");

            migrationBuilder.DropColumn(
                name: "LogicId",
                table: "lounge_messages");

            migrationBuilder.DropColumn(
                name: "LogicName",
                table: "lounge_messages");

            migrationBuilder.DropColumn(
                name: "LogicRunId",
                table: "lounge_messages");

            migrationBuilder.DropColumn(
                name: "NoticeKind",
                table: "lounge_messages");

            migrationBuilder.DropColumn(
                name: "SensorId",
                table: "lounge_messages");

            migrationBuilder.DropColumn(
                name: "Title",
                table: "lounge_messages");

            migrationBuilder.DropColumn(
                name: "LogicRunId",
                table: "board_messages");
        }
    }
}
