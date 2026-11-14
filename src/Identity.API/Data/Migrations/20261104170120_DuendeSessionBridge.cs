using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Identity.API.Data.Migrations
{
    /// <inheritdoc />
    public partial class DuendeSessionBridge : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "ServerSessionKey",
                table: "AccountSessions",
                type: "text",
                nullable: true);

            migrationBuilder.CreateTable(
                name: "ApiValidationCredentials",
                columns: table => new
                {
                    Name = table.Column<string>(type: "text", nullable: false),
                    SecretHash = table.Column<string>(type: "text", nullable: false),
                    Active = table.Column<bool>(type: "boolean", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_ApiValidationCredentials", x => x.Name);
                });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "ApiValidationCredentials");

            migrationBuilder.DropColumn(
                name: "ServerSessionKey",
                table: "AccountSessions");
        }
    }
}
