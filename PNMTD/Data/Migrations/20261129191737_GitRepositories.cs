using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace PNMTD.Data.Migrations
{
    /// <inheritdoc />
    public partial class GitRepositories : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "SourceCommit",
                table: "kb_revisions",
                type: "character varying(64)",
                maxLength: 64,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "SourceBlob",
                table: "kb_pages",
                type: "character varying(64)",
                maxLength: 64,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "SourceCommit",
                table: "kb_pages",
                type: "character varying(64)",
                maxLength: 64,
                nullable: true);

            migrationBuilder.AddColumn<DateTime>(
                name: "SourceLinkedAt",
                table: "kb_pages",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "SourceLinkedBy",
                table: "kb_pages",
                type: "uuid",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "SourceLinkedByName",
                table: "kb_pages",
                type: "character varying(200)",
                maxLength: 200,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "SourceMessage",
                table: "kb_pages",
                type: "character varying(300)",
                maxLength: 300,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "SourcePath",
                table: "kb_pages",
                type: "character varying(1024)",
                maxLength: 1024,
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "SourceRepositoryId",
                table: "kb_pages",
                type: "uuid",
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "SourceState",
                table: "kb_pages",
                type: "integer",
                nullable: true);

            migrationBuilder.CreateTable(
                name: "repositories",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    Name = table.Column<string>(type: "character varying(80)", maxLength: 80, nullable: false),
                    NormalizedName = table.Column<string>(type: "character varying(80)", maxLength: 80, nullable: false),
                    Url = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: false),
                    Host = table.Column<string>(type: "character varying(253)", maxLength: 253, nullable: false),
                    Access = table.Column<int>(type: "integer", nullable: false),
                    Username = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: true),
                    SkipTlsVerify = table.Column<bool>(type: "boolean", nullable: false),
                    PublicKey = table.Column<string>(type: "text", nullable: true),
                    KeyFingerprint = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: true),
                    KeyCreatedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    HostKeyFingerprint = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: true),
                    Branch = table.Column<string>(type: "character varying(255)", maxLength: 255, nullable: true),
                    FetchMinutes = table.Column<int>(type: "integer", nullable: false),
                    AutoFetch = table.Column<bool>(type: "boolean", nullable: false),
                    State = table.Column<int>(type: "integer", nullable: false),
                    HeadCommit = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: true),
                    SizeBytes = table.Column<long>(type: "bigint", nullable: true),
                    LastFetchAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    LastSuccessAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    Failures = table.Column<int>(type: "integer", nullable: false),
                    LastError = table.Column<string>(type: "character varying(1000)", maxLength: 1000, nullable: true),
                    CreatedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    CreatedBy = table.Column<Guid>(type: "uuid", nullable: true),
                    CreatedByName = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: true),
                    UpdatedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_repositories", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "repository_fetches",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    RepositoryId = table.Column<Guid>(type: "uuid", nullable: false),
                    StartedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    FinishedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    Trigger = table.Column<int>(type: "integer", nullable: false),
                    ByName = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: true),
                    FromCommit = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: true),
                    ToCommit = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: true),
                    PagesChanged = table.Column<int>(type: "integer", nullable: false),
                    PagesMissing = table.Column<int>(type: "integer", nullable: false),
                    PagesRefused = table.Column<int>(type: "integer", nullable: false),
                    Error = table.Column<string>(type: "character varying(1000)", maxLength: 1000, nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_repository_fetches", x => x.Id);
                    table.ForeignKey(
                        name: "FK_repository_fetches_repositories_RepositoryId",
                        column: x => x.RepositoryId,
                        principalTable: "repositories",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "IX_kb_pages_SourceRepositoryId_SourcePath",
                table: "kb_pages",
                columns: new[] { "SourceRepositoryId", "SourcePath" },
                unique: true,
                filter: "\"SourceRepositoryId\" IS NOT NULL");

            migrationBuilder.AddCheckConstraint(
                name: "CK_kb_pages_source",
                table: "kb_pages",
                sql: "(\"SourceRepositoryId\" IS NULL) = (\"SourcePath\" IS NULL)");

            migrationBuilder.CreateIndex(
                name: "IX_repositories_NormalizedName",
                table: "repositories",
                column: "NormalizedName",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_repository_fetches_RepositoryId_StartedAt",
                table: "repository_fetches",
                columns: new[] { "RepositoryId", "StartedAt" });

            migrationBuilder.CreateIndex(
                name: "IX_repository_fetches_StartedAt",
                table: "repository_fetches",
                column: "StartedAt");

            migrationBuilder.AddForeignKey(
                name: "FK_kb_pages_repositories_SourceRepositoryId",
                table: "kb_pages",
                column: "SourceRepositoryId",
                principalTable: "repositories",
                principalColumn: "Id",
                onDelete: ReferentialAction.Restrict);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropForeignKey(
                name: "FK_kb_pages_repositories_SourceRepositoryId",
                table: "kb_pages");

            migrationBuilder.DropTable(
                name: "repository_fetches");

            migrationBuilder.DropTable(
                name: "repositories");

            migrationBuilder.DropIndex(
                name: "IX_kb_pages_SourceRepositoryId_SourcePath",
                table: "kb_pages");

            migrationBuilder.DropCheckConstraint(
                name: "CK_kb_pages_source",
                table: "kb_pages");

            migrationBuilder.DropColumn(
                name: "SourceCommit",
                table: "kb_revisions");

            migrationBuilder.DropColumn(
                name: "SourceBlob",
                table: "kb_pages");

            migrationBuilder.DropColumn(
                name: "SourceCommit",
                table: "kb_pages");

            migrationBuilder.DropColumn(
                name: "SourceLinkedAt",
                table: "kb_pages");

            migrationBuilder.DropColumn(
                name: "SourceLinkedBy",
                table: "kb_pages");

            migrationBuilder.DropColumn(
                name: "SourceLinkedByName",
                table: "kb_pages");

            migrationBuilder.DropColumn(
                name: "SourceMessage",
                table: "kb_pages");

            migrationBuilder.DropColumn(
                name: "SourcePath",
                table: "kb_pages");

            migrationBuilder.DropColumn(
                name: "SourceRepositoryId",
                table: "kb_pages");

            migrationBuilder.DropColumn(
                name: "SourceState",
                table: "kb_pages");
        }
    }
}
