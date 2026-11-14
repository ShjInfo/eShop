using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Identity.API.Data.Migrations
{
    /// <inheritdoc />
    public partial class DatabaseRolePermissions : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "AccountRolePermissions",
                columns: table => new
                {
                    RoleId = table.Column<string>(type: "text", nullable: false),
                    Scope = table.Column<string>(type: "character varying(80)", maxLength: 80, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_AccountRolePermissions", x => new { x.RoleId, x.Scope });
                    table.ForeignKey(
                        name: "FK_AccountRolePermissions_AspNetRoles_RoleId",
                        column: x => x.RoleId,
                        principalTable: "AspNetRoles",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });
            // Import the previous grants once; later changes remain database-owned across restarts.
            migrationBuilder.Sql("""
                INSERT INTO "AccountRolePermissions" ("RoleId", "Scope")
                SELECT r."Id", p.scope FROM "AspNetRoles" r
                JOIN (VALUES
                    ('Registered', 'orders'), ('Registered', 'basket'),
                    ('Registered', 'shops'), ('Registered', 'webhooks'),
                    ('Guests', 'orders'), ('Guests', 'basket'),
                    ('PlatformAdministrators', 'platform-admin')
                ) AS p(role_name, scope) ON r."Name" = p.role_name
                ON CONFLICT DO NOTHING;
                """);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "AccountRolePermissions");
        }
    }
}
