using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Identity.API.Data.Migrations
{
    /// <inheritdoc />
    public partial class DatabaseSecurityAudit : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "AccountSecurityEvents",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    OccurredOnUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    UserId = table.Column<string>(type: "text", nullable: true),
                    ActorUserId = table.Column<string>(type: "text", nullable: true),
                    SessionId = table.Column<Guid>(type: "uuid", nullable: true),
                    PersonGuid = table.Column<Guid>(type: "uuid", nullable: true),
                    Kind = table.Column<string>(type: "character varying(80)", maxLength: 80, nullable: false),
                    Allowed = table.Column<bool>(type: "boolean", nullable: false),
                    Details = table.Column<string>(type: "character varying(2000)", maxLength: 2000, nullable: true),
                    ObservedDevice = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_AccountSecurityEvents", x => x.Id);
                });

            migrationBuilder.CreateIndex(
                name: "IX_AccountSecurityEvents_SessionId",
                table: "AccountSecurityEvents",
                column: "SessionId");

            migrationBuilder.CreateIndex(
                name: "IX_AccountSecurityEvents_UserId_OccurredOnUtc",
                table: "AccountSecurityEvents",
                columns: new[] { "UserId", "OccurredOnUtc" });
            migrationBuilder.Sql("""
                INSERT INTO "AccountSecurityEvents"("Id","OccurredOnUtc","UserId","PersonGuid","Kind","Allowed","Details")
                SELECT gen_random_uuid(),CURRENT_TIMESTAMP,"UserId","PersonGuid",'person_binding_imported',TRUE,'Existing identity association preserved by migration'
                FROM "AccountPersonBindings";
                """);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "AccountSecurityEvents");
        }
    }
}
