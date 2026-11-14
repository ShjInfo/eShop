using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Identity.API.Data.Migrations
{
    /// <inheritdoc />
    public partial class UnifiedAccountSessions : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "AccountPersonBindings",
                columns: table => new
                {
                    UserId = table.Column<string>(type: "text", nullable: false),
                    PersonGuid = table.Column<Guid>(type: "uuid", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_AccountPersonBindings", x => x.UserId);
                    table.ForeignKey(
                        name: "FK_AccountPersonBindings_AspNetUsers_UserId",
                        column: x => x.UserId,
                        principalTable: "AspNetUsers",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "AccountSessions",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    UserId = table.Column<string>(type: "text", nullable: false),
                    MachineId = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                    SecurityStamp = table.Column<string>(type: "text", nullable: false),
                    CreatedOnUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    ExpiresOnUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    RevokedOnUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_AccountSessions", x => x.Id);
                    table.ForeignKey(
                        name: "FK_AccountSessions_AspNetUsers_UserId",
                        column: x => x.UserId,
                        principalTable: "AspNetUsers",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "AccountRefreshCredentials",
                columns: table => new
                {
                    Hash = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    SessionId = table.Column<Guid>(type: "uuid", nullable: false),
                    ConsumedOnUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_AccountRefreshCredentials", x => x.Hash);
                    table.ForeignKey(
                        name: "FK_AccountRefreshCredentials_AccountSessions_SessionId",
                        column: x => x.SessionId,
                        principalTable: "AccountSessions",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "IX_AccountPersonBindings_PersonGuid",
                table: "AccountPersonBindings",
                column: "PersonGuid",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_AccountRefreshCredentials_SessionId",
                table: "AccountRefreshCredentials",
                column: "SessionId");

            migrationBuilder.CreateIndex(
                name: "IX_AccountSessions_UserId",
                table: "AccountSessions",
                column: "UserId");
            migrationBuilder.Sql("""
                DO $$ BEGIN
                    IF EXISTS(SELECT 1 FROM "AspNetUserClaims" WHERE "ClaimType"='global_person_id'
                        AND ("ClaimValue" IS NULL OR "ClaimValue"::uuid='00000000-0000-0000-0000-000000000000'::uuid)) THEN
                        RAISE EXCEPTION 'Invalid existing person association; migration stopped without changing account identities.';
                    END IF;
                    IF EXISTS(SELECT 1 FROM "AspNetUserClaims" WHERE "ClaimType"='global_person_id' GROUP BY "UserId" HAVING COUNT(DISTINCT "ClaimValue"::uuid)>1)
                        OR EXISTS(SELECT 1 FROM "AspNetUserClaims" WHERE "ClaimType"='global_person_id' GROUP BY "ClaimValue"::uuid HAVING COUNT(DISTINCT "UserId")>1) THEN
                        RAISE EXCEPTION 'Conflicting existing person associations; migration stopped without transferring ownership.';
                    END IF;
                    INSERT INTO "AccountPersonBindings"("UserId","PersonGuid")
                        SELECT DISTINCT "UserId","ClaimValue"::uuid FROM "AspNetUserClaims" WHERE "ClaimType"='global_person_id';
                END $$;
                """);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "AccountPersonBindings");

            migrationBuilder.DropTable(
                name: "AccountRefreshCredentials");

            migrationBuilder.DropTable(
                name: "AccountSessions");
        }
    }
}
