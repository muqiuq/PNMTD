using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace PNMTD.Data.Migrations
{
    /// <inheritdoc />
    public partial class FixRun1WarningsAcknowledge : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<int>(
                name: "AcknowledgeCode",
                table: "sensors",
                type: "integer",
                nullable: false,
                defaultValue: 0);

            migrationBuilder.AddColumn<string>(
                name: "AcknowledgeMessage",
                table: "sensors",
                type: "character varying(200)",
                maxLength: 200,
                nullable: false,
                defaultValue: "");

            migrationBuilder.AddColumn<bool>(
                name: "Acknowledgeable",
                table: "sensors",
                type: "boolean",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<bool>(
                name: "Warnings",
                table: "notificationrules",
                type: "boolean",
                nullable: false,
                defaultValue: false);

            // fix-run1 custom: the acknowledgement's defaults for the sensors there are (docs/fix-run1-plan.md §4.2): 201 Acknowledged.
            migrationBuilder.Sql("""UPDATE sensors SET "AcknowledgeCode" = 201, "AcknowledgeMessage" = 'Acknowledged';""");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "AcknowledgeCode",
                table: "sensors");

            migrationBuilder.DropColumn(
                name: "AcknowledgeMessage",
                table: "sensors");

            migrationBuilder.DropColumn(
                name: "Acknowledgeable",
                table: "sensors");

            migrationBuilder.DropColumn(
                name: "Warnings",
                table: "notificationrules");
        }
    }
}
