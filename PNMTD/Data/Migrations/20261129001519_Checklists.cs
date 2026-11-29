using System;
using Microsoft.EntityFrameworkCore.Migrations;
using Npgsql.EntityFrameworkCore.PostgreSQL.Metadata;

#nullable disable

namespace PNMTD.Data.Migrations
{
    /// <inheritdoc />
    public partial class Checklists : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropCheckConstraint(
                name: "CK_file_uses_one_owner",
                table: "file_uses");

            migrationBuilder.AddColumn<Guid>(
                name: "ChecklistRunId",
                table: "file_uses",
                type: "uuid",
                nullable: true);

            migrationBuilder.CreateTable(
                name: "checklist_settings",
                columns: table => new
                {
                    Id = table.Column<int>(type: "integer", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    Settings = table.Column<string>(type: "jsonb", nullable: false),
                    UpdatedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_checklist_settings", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "checklists",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    Name = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false),
                    NormalizedName = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false),
                    Summary = table.Column<string>(type: "character varying(300)", maxLength: 300, nullable: true),
                    Description = table.Column<string>(type: "text", nullable: false),
                    PlainText = table.Column<string>(type: "text", nullable: false),
                    OwnerId = table.Column<Guid>(type: "uuid", nullable: true),
                    Color = table.Column<string>(type: "character varying(7)", maxLength: 7, nullable: true),
                    ArchivedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    CurrentRevisionId = table.Column<Guid>(type: "uuid", nullable: true),
                    RevisionNumber = table.Column<int>(type: "integer", nullable: false),
                    CreatedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    CreatedBy = table.Column<Guid>(type: "uuid", nullable: true),
                    CreatedByName = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: true),
                    UpdatedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    UpdatedBy = table.Column<Guid>(type: "uuid", nullable: true),
                    UpdatedByName = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_checklists", x => x.Id);
                    table.ForeignKey(
                        name: "FK_checklists_users_OwnerId",
                        column: x => x.OwnerId,
                        principalTable: "users",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.SetNull);
                });

            migrationBuilder.CreateTable(
                name: "checklist_assignments",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    ChecklistId = table.Column<Guid>(type: "uuid", nullable: false),
                    Name = table.Column<string>(type: "character varying(60)", maxLength: 60, nullable: false),
                    Enabled = table.Column<bool>(type: "boolean", nullable: false),
                    Assignee = table.Column<int>(type: "integer", nullable: false),
                    AssigneeId = table.Column<Guid>(type: "uuid", nullable: true),
                    StandInUserId = table.Column<Guid>(type: "uuid", nullable: true),
                    StandInGroupId = table.Column<Guid>(type: "uuid", nullable: true),
                    Schedule = table.Column<string>(type: "jsonb", nullable: false),
                    DueAfterMinutes = table.Column<int>(type: "integer", nullable: true),
                    RemindBeforeMinutes = table.Column<int>(type: "integer", nullable: true),
                    EscalateAfterMinutes = table.Column<int>(type: "integer", nullable: true),
                    AlsoOnClosedDays = table.Column<bool>(type: "boolean", nullable: false),
                    ContinuesFromId = table.Column<Guid>(type: "uuid", nullable: true),
                    AlertLevel = table.Column<int>(type: "integer", nullable: false),
                    SensorHostId = table.Column<Guid>(type: "uuid", nullable: true),
                    SensorId = table.Column<Guid>(type: "uuid", nullable: true),
                    CreatedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    UpdatedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_checklist_assignments", x => x.Id);
                    table.CheckConstraint("CK_checklist_assignments_one_stand_in", "num_nonnulls(\"StandInUserId\", \"StandInGroupId\") <= 1");
                    table.ForeignKey(
                        name: "FK_checklist_assignments_checklist_assignments_ContinuesFromId",
                        column: x => x.ContinuesFromId,
                        principalTable: "checklist_assignments",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.SetNull);
                    table.ForeignKey(
                        name: "FK_checklist_assignments_checklists_ChecklistId",
                        column: x => x.ChecklistId,
                        principalTable: "checklists",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "FK_checklist_assignments_groups_StandInGroupId",
                        column: x => x.StandInGroupId,
                        principalTable: "groups",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.SetNull);
                    table.ForeignKey(
                        name: "FK_checklist_assignments_hosts_SensorHostId",
                        column: x => x.SensorHostId,
                        principalTable: "hosts",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.SetNull);
                    table.ForeignKey(
                        name: "FK_checklist_assignments_sensors_SensorId",
                        column: x => x.SensorId,
                        principalTable: "sensors",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.SetNull);
                    table.ForeignKey(
                        name: "FK_checklist_assignments_users_StandInUserId",
                        column: x => x.StandInUserId,
                        principalTable: "users",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.SetNull);
                });

            migrationBuilder.CreateTable(
                name: "checklist_links",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    ChecklistId = table.Column<Guid>(type: "uuid", nullable: false),
                    PageId = table.Column<Guid>(type: "uuid", nullable: true),
                    HostId = table.Column<Guid>(type: "uuid", nullable: true),
                    LocationId = table.Column<Guid>(type: "uuid", nullable: true),
                    ResponsibilityId = table.Column<Guid>(type: "uuid", nullable: true),
                    CreatedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    CreatedBy = table.Column<Guid>(type: "uuid", nullable: true),
                    CreatedByName = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_checklist_links", x => x.Id);
                    table.CheckConstraint("CK_checklist_links_one_target", "num_nonnulls(\"PageId\", \"HostId\", \"LocationId\", \"ResponsibilityId\") = 1");
                    table.ForeignKey(
                        name: "FK_checklist_links_checklists_ChecklistId",
                        column: x => x.ChecklistId,
                        principalTable: "checklists",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "FK_checklist_links_hosts_HostId",
                        column: x => x.HostId,
                        principalTable: "hosts",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "FK_checklist_links_kb_pages_PageId",
                        column: x => x.PageId,
                        principalTable: "kb_pages",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "FK_checklist_links_locations_LocationId",
                        column: x => x.LocationId,
                        principalTable: "locations",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "FK_checklist_links_responsibilities_ResponsibilityId",
                        column: x => x.ResponsibilityId,
                        principalTable: "responsibilities",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "checklist_revisions",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    ChecklistId = table.Column<Guid>(type: "uuid", nullable: false),
                    Number = table.Column<int>(type: "integer", nullable: false),
                    Content = table.Column<string>(type: "jsonb", nullable: false),
                    CreatedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    CreatedBy = table.Column<Guid>(type: "uuid", nullable: true),
                    CreatedByName = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_checklist_revisions", x => x.Id);
                    table.ForeignKey(
                        name: "FK_checklist_revisions_checklists_ChecklistId",
                        column: x => x.ChecklistId,
                        principalTable: "checklists",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "checklist_runs",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    ChecklistId = table.Column<Guid>(type: "uuid", nullable: false),
                    RevisionId = table.Column<Guid>(type: "uuid", nullable: false),
                    AssignmentId = table.Column<Guid>(type: "uuid", nullable: true),
                    OccurrenceDate = table.Column<DateOnly>(type: "date", nullable: true),
                    OccurrenceKey = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: true),
                    OpensAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    DueAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    WindowEndsAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    AssigneeUserId = table.Column<Guid>(type: "uuid", nullable: true),
                    AssigneeName = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: true),
                    AssigneeAs = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: true),
                    State = table.Column<int>(type: "integer", nullable: false),
                    StartedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    StartedBy = table.Column<Guid>(type: "uuid", nullable: true),
                    StartedByName = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: true),
                    CompletedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    CompletedBy = table.Column<Guid>(type: "uuid", nullable: true),
                    CompletedByName = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: true),
                    Late = table.Column<bool>(type: "boolean", nullable: false),
                    HandoverNote = table.Column<string>(type: "character varying(2000)", maxLength: 2000, nullable: true),
                    Note = table.Column<string>(type: "character varying(2000)", maxLength: 2000, nullable: true),
                    HostId = table.Column<Guid>(type: "uuid", nullable: true),
                    LocationId = table.Column<Guid>(type: "uuid", nullable: true),
                    Reason = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: true),
                    ReopenedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    ReopenedByName = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: true),
                    ReopenReason = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: true),
                    RemindersSent = table.Column<int>(type: "integer", nullable: false),
                    CreatedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    UpdatedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_checklist_runs", x => x.Id);
                    table.ForeignKey(
                        name: "FK_checklist_runs_checklist_assignments_AssignmentId",
                        column: x => x.AssignmentId,
                        principalTable: "checklist_assignments",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.SetNull);
                    table.ForeignKey(
                        name: "FK_checklist_runs_checklist_revisions_RevisionId",
                        column: x => x.RevisionId,
                        principalTable: "checklist_revisions",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_checklist_runs_checklists_ChecklistId",
                        column: x => x.ChecklistId,
                        principalTable: "checklists",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "FK_checklist_runs_hosts_HostId",
                        column: x => x.HostId,
                        principalTable: "hosts",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.SetNull);
                    table.ForeignKey(
                        name: "FK_checklist_runs_locations_LocationId",
                        column: x => x.LocationId,
                        principalTable: "locations",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.SetNull);
                });

            migrationBuilder.CreateTable(
                name: "checklist_run_items",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    RunId = table.Column<Guid>(type: "uuid", nullable: false),
                    ItemKey = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: false),
                    Outcome = table.Column<int>(type: "integer", nullable: true),
                    Value = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: true),
                    Comment = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: true),
                    ByUserId = table.Column<Guid>(type: "uuid", nullable: true),
                    ByName = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: true),
                    At = table.Column<DateTime>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_checklist_run_items", x => x.Id);
                    table.ForeignKey(
                        name: "FK_checklist_run_items_checklist_runs_RunId",
                        column: x => x.RunId,
                        principalTable: "checklist_runs",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "IX_file_uses_ChecklistRunId_FileId",
                table: "file_uses",
                columns: new[] { "ChecklistRunId", "FileId" },
                unique: true,
                filter: "\"ChecklistRunId\" IS NOT NULL");

            migrationBuilder.AddCheckConstraint(
                name: "CK_file_uses_one_owner",
                table: "file_uses",
                sql: "num_nonnulls(\"PageId\", \"LocationId\", \"ResponsibilityId\", \"BoardId\", \"LicenseId\", \"ChecklistRunId\") = 1");

            migrationBuilder.CreateIndex(
                name: "IX_checklist_assignments_ChecklistId_Name",
                table: "checklist_assignments",
                columns: new[] { "ChecklistId", "Name" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_checklist_assignments_ContinuesFromId",
                table: "checklist_assignments",
                column: "ContinuesFromId");

            migrationBuilder.CreateIndex(
                name: "IX_checklist_assignments_SensorHostId",
                table: "checklist_assignments",
                column: "SensorHostId");

            migrationBuilder.CreateIndex(
                name: "IX_checklist_assignments_SensorId",
                table: "checklist_assignments",
                column: "SensorId");

            migrationBuilder.CreateIndex(
                name: "IX_checklist_assignments_StandInGroupId",
                table: "checklist_assignments",
                column: "StandInGroupId");

            migrationBuilder.CreateIndex(
                name: "IX_checklist_assignments_StandInUserId",
                table: "checklist_assignments",
                column: "StandInUserId");

            migrationBuilder.CreateIndex(
                name: "IX_checklist_links_ChecklistId",
                table: "checklist_links",
                column: "ChecklistId");

            migrationBuilder.CreateIndex(
                name: "IX_checklist_links_HostId_ChecklistId",
                table: "checklist_links",
                columns: new[] { "HostId", "ChecklistId" },
                unique: true,
                filter: "\"HostId\" IS NOT NULL");

            migrationBuilder.CreateIndex(
                name: "IX_checklist_links_LocationId_ChecklistId",
                table: "checklist_links",
                columns: new[] { "LocationId", "ChecklistId" },
                unique: true,
                filter: "\"LocationId\" IS NOT NULL");

            migrationBuilder.CreateIndex(
                name: "IX_checklist_links_PageId_ChecklistId",
                table: "checklist_links",
                columns: new[] { "PageId", "ChecklistId" },
                unique: true,
                filter: "\"PageId\" IS NOT NULL");

            migrationBuilder.CreateIndex(
                name: "IX_checklist_links_ResponsibilityId_ChecklistId",
                table: "checklist_links",
                columns: new[] { "ResponsibilityId", "ChecklistId" },
                unique: true,
                filter: "\"ResponsibilityId\" IS NOT NULL");

            migrationBuilder.CreateIndex(
                name: "IX_checklist_revisions_ChecklistId_Number",
                table: "checklist_revisions",
                columns: new[] { "ChecklistId", "Number" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_checklist_run_items_RunId_ItemKey",
                table: "checklist_run_items",
                columns: new[] { "RunId", "ItemKey" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_checklist_runs_AssigneeUserId",
                table: "checklist_runs",
                column: "AssigneeUserId");

            migrationBuilder.CreateIndex(
                name: "IX_checklist_runs_AssignmentId_OccurrenceKey",
                table: "checklist_runs",
                columns: new[] { "AssignmentId", "OccurrenceKey" },
                unique: true,
                filter: "\"AssignmentId\" IS NOT NULL");

            migrationBuilder.CreateIndex(
                name: "IX_checklist_runs_ChecklistId_CreatedAt",
                table: "checklist_runs",
                columns: new[] { "ChecklistId", "CreatedAt" });

            migrationBuilder.CreateIndex(
                name: "IX_checklist_runs_HostId",
                table: "checklist_runs",
                column: "HostId");

            migrationBuilder.CreateIndex(
                name: "IX_checklist_runs_LocationId",
                table: "checklist_runs",
                column: "LocationId");

            migrationBuilder.CreateIndex(
                name: "IX_checklist_runs_OccurrenceDate",
                table: "checklist_runs",
                column: "OccurrenceDate");

            migrationBuilder.CreateIndex(
                name: "IX_checklist_runs_RevisionId",
                table: "checklist_runs",
                column: "RevisionId");

            migrationBuilder.CreateIndex(
                name: "IX_checklist_runs_State_DueAt",
                table: "checklist_runs",
                columns: new[] { "State", "DueAt" });

            migrationBuilder.CreateIndex(
                name: "IX_checklists_NormalizedName",
                table: "checklists",
                column: "NormalizedName",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_checklists_OwnerId",
                table: "checklists",
                column: "OwnerId");

            migrationBuilder.AddForeignKey(
                name: "FK_file_uses_checklist_runs_ChecklistRunId",
                table: "file_uses",
                column: "ChecklistRunId",
                principalTable: "checklist_runs",
                principalColumn: "Id",
                onDelete: ReferentialAction.Cascade);

            // checklists custom: the checklists' settings row (docs/checklists-plan.md §8.1, §11), with the defaults of new assignments.
            migrationBuilder.Sql("""
                INSERT INTO checklist_settings ("Id", "Settings", "UpdatedAt")
                VALUES (1, '{"dueAfterMinutes":60,"remindBeforeMinutes":15,"escalateAfterMinutes":30,"alertLevel":"Warning","sensorHostId":null}', now())
                ON CONFLICT ("Id") DO NOTHING;
                """);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropForeignKey(
                name: "FK_file_uses_checklist_runs_ChecklistRunId",
                table: "file_uses");

            migrationBuilder.DropTable(
                name: "checklist_links");

            migrationBuilder.DropTable(
                name: "checklist_run_items");

            migrationBuilder.DropTable(
                name: "checklist_settings");

            migrationBuilder.DropTable(
                name: "checklist_runs");

            migrationBuilder.DropTable(
                name: "checklist_assignments");

            migrationBuilder.DropTable(
                name: "checklist_revisions");

            migrationBuilder.DropTable(
                name: "checklists");

            migrationBuilder.DropIndex(
                name: "IX_file_uses_ChecklistRunId_FileId",
                table: "file_uses");

            migrationBuilder.DropCheckConstraint(
                name: "CK_file_uses_one_owner",
                table: "file_uses");

            migrationBuilder.DropColumn(
                name: "ChecklistRunId",
                table: "file_uses");

            migrationBuilder.AddCheckConstraint(
                name: "CK_file_uses_one_owner",
                table: "file_uses",
                sql: "num_nonnulls(\"PageId\", \"LocationId\", \"ResponsibilityId\", \"BoardId\", \"LicenseId\") = 1");
        }
    }
}
