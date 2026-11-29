using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace PNMTD.Data.Migrations
{
    /// <inheritdoc />
    public partial class ChecklistsCore : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<Guid>(
                name: "PhotoFileId",
                table: "checklist_run_items",
                type: "uuid",
                nullable: true);

            migrationBuilder.CreateIndex(
                name: "IX_checklist_run_items_PhotoFileId",
                table: "checklist_run_items",
                column: "PhotoFileId");

            migrationBuilder.AddForeignKey(
                name: "FK_checklist_run_items_files_PhotoFileId",
                table: "checklist_run_items",
                column: "PhotoFileId",
                principalTable: "files",
                principalColumn: "Id",
                onDelete: ReferentialAction.SetNull);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropForeignKey(
                name: "FK_checklist_run_items_files_PhotoFileId",
                table: "checklist_run_items");

            migrationBuilder.DropIndex(
                name: "IX_checklist_run_items_PhotoFileId",
                table: "checklist_run_items");

            migrationBuilder.DropColumn(
                name: "PhotoFileId",
                table: "checklist_run_items");
        }
    }
}
