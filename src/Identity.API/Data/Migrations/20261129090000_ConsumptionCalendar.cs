namespace eShop.Identity.API.Data.Migrations;

[DbContext(typeof(ApplicationDbContext))]
[Migration("20261129090000_ConsumptionCalendar")]
public sealed class ConsumptionCalendar : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder) => migrationBuilder.Sql("""
        CREATE TABLE "ConsumptionCalendarSnapshots" (
            "UserId" text PRIMARY KEY REFERENCES "AspNetUsers" ("Id") ON DELETE CASCADE,
            "Version" text NOT NULL,
            "PublishedAt" timestamp with time zone NOT NULL,
            "Payload" text NOT NULL
        );
        """);

    protected override void Down(MigrationBuilder migrationBuilder) =>
        migrationBuilder.Sql("""DROP TABLE "ConsumptionCalendarSnapshots";""");
}
