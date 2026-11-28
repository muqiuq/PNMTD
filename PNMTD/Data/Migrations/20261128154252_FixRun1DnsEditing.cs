using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace PNMTD.Data.Migrations
{
    /// <inheritdoc />
    public partial class FixRun1DnsEditing : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "LastAnswers",
                table: "dnszones",
                type: "jsonb",
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "ActualPriority",
                table: "dnszoneentries",
                type: "integer",
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "Priority",
                table: "dnszoneentries",
                type: "integer",
                nullable: true);

            // fix-run1 custom: every zone read again by the new parser (docs/fix-run1-plan.md §10.2), so MX entries get their
            // priority and records it couldn't read before ($ORIGIN, relative names) their entries; DnsCheckTask keeps the
            // entries' ids and Ignore where it can.
            migrationBuilder.Sql("""UPDATE dnszones SET "RequiresProcessing" = true;""");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "LastAnswers",
                table: "dnszones");

            migrationBuilder.DropColumn(
                name: "ActualPriority",
                table: "dnszoneentries");

            migrationBuilder.DropColumn(
                name: "Priority",
                table: "dnszoneentries");
        }
    }
}
