using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace PNMTD.Data.Migrations
{
    /// <inheritdoc />
    public partial class KbNavigation : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "kb_books",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    Name = table.Column<string>(type: "character varying(120)", maxLength: 120, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_kb_books", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "kb_navigation_settings",
                columns: table => new
                {
                    Id = table.Column<int>(type: "integer", nullable: false),
                    FoldersEnabled = table.Column<bool>(type: "boolean", nullable: false),
                    BooksEnabled = table.Column<bool>(type: "boolean", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_kb_navigation_settings", x => x.Id);
                    table.CheckConstraint("CK_kb_navigation_singleton", "\"Id\" = 1");
                });

            migrationBuilder.CreateTable(
                name: "kb_folders",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    BookId = table.Column<Guid>(type: "uuid", nullable: false),
                    ParentId = table.Column<Guid>(type: "uuid", nullable: true),
                    Name = table.Column<string>(type: "character varying(120)", maxLength: 120, nullable: false),
                    Color = table.Column<string>(type: "character varying(7)", maxLength: 7, nullable: true),
                    IsDefault = table.Column<bool>(type: "boolean", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_kb_folders", x => x.Id);
                    table.CheckConstraint("CK_kb_folder_root", "\"ParentId\" IS NULL OR (NOT \"IsDefault\" AND \"ParentId\" <> \"Id\")");
                    table.ForeignKey(
                        name: "FK_kb_folders_kb_books_BookId",
                        column: x => x.BookId,
                        principalTable: "kb_books",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_kb_folders_kb_folders_ParentId",
                        column: x => x.ParentId,
                        principalTable: "kb_folders",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.InsertData(
                table: "kb_books",
                columns: new[] { "Id", "Name" },
                values: new object[] { new Guid("8faefef6-34a7-4125-91ad-8a690a46fdba"), "Knowledge base" });

            migrationBuilder.InsertData(
                table: "kb_navigation_settings",
                columns: new[] { "Id", "BooksEnabled", "FoldersEnabled" },
                values: new object[] { 1, false, false });

            migrationBuilder.InsertData(
                table: "kb_folders",
                columns: new[] { "Id", "BookId", "Color", "IsDefault", "Name", "ParentId" },
                values: new object[] { new Guid("5db9eb9d-d098-49e9-9291-dbd5224fcd3c"), new Guid("8faefef6-34a7-4125-91ad-8a690a46fdba"), null, true, "General", null });

            migrationBuilder.AddColumn<Guid>(
                name: "FolderId",
                table: "kb_pages",
                type: "uuid",
                nullable: false,
                defaultValue: new Guid("5db9eb9d-d098-49e9-9291-dbd5224fcd3c"));

            migrationBuilder.CreateIndex(
                name: "IX_kb_pages_FolderId",
                table: "kb_pages",
                column: "FolderId");

            migrationBuilder.CreateIndex(
                name: "IX_kb_folders_BookId",
                table: "kb_folders",
                column: "BookId",
                unique: true,
                filter: "\"IsDefault\"");

            migrationBuilder.CreateIndex(
                name: "IX_kb_folders_ParentId",
                table: "kb_folders",
                column: "ParentId");

            migrationBuilder.AddForeignKey(
                name: "FK_kb_pages_kb_folders_FolderId",
                table: "kb_pages",
                column: "FolderId",
                principalTable: "kb_folders",
                principalColumn: "Id",
                onDelete: ReferentialAction.Restrict);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropForeignKey(
                name: "FK_kb_pages_kb_folders_FolderId",
                table: "kb_pages");

            migrationBuilder.DropTable(
                name: "kb_folders");

            migrationBuilder.DropTable(
                name: "kb_navigation_settings");

            migrationBuilder.DropTable(
                name: "kb_books");

            migrationBuilder.DropIndex(
                name: "IX_kb_pages_FolderId",
                table: "kb_pages");

            migrationBuilder.DropColumn(
                name: "FolderId",
                table: "kb_pages");
        }
    }
}
