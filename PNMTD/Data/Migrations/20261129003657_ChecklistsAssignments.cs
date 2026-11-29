using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace PNMTD.Data.Migrations
{
    /// <inheritdoc />
    public partial class ChecklistsAssignments : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<Guid>(
                name: "AssigneeGroupId",
                table: "checklist_runs",
                type: "uuid",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "SensorKey",
                table: "checklist_assignments",
                type: "character varying(80)",
                maxLength: 80,
                nullable: true);

            migrationBuilder.CreateIndex(
                name: "IX_checklist_runs_AssigneeGroupId",
                table: "checklist_runs",
                column: "AssigneeGroupId");

            migrationBuilder.AddForeignKey(
                name: "FK_checklist_runs_groups_AssigneeGroupId",
                table: "checklist_runs",
                column: "AssigneeGroupId",
                principalTable: "groups",
                principalColumn: "Id",
                onDelete: ReferentialAction.SetNull);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropForeignKey(
                name: "FK_checklist_runs_groups_AssigneeGroupId",
                table: "checklist_runs");

            migrationBuilder.DropIndex(
                name: "IX_checklist_runs_AssigneeGroupId",
                table: "checklist_runs");

            migrationBuilder.DropColumn(
                name: "AssigneeGroupId",
                table: "checklist_runs");

            migrationBuilder.DropColumn(
                name: "SensorKey",
                table: "checklist_assignments");
        }
    }
}
