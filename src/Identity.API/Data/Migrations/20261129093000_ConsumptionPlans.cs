namespace eShop.Identity.API.Data.Migrations;

[DbContext(typeof(ApplicationDbContext))]
[Migration("20261129093000_ConsumptionPlans")]
public sealed class ConsumptionPlans : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder) => migrationBuilder.Sql("""
        CREATE TABLE "ConsumptionPlans" (
            "UserId" text NOT NULL REFERENCES "AspNetUsers" ("Id") ON DELETE CASCADE,
            "Month" date NOT NULL,
            "Payload" text NOT NULL,
            PRIMARY KEY ("UserId", "Month")
        );
        """);

    protected override void Down(MigrationBuilder migrationBuilder) =>
        migrationBuilder.Sql("""DROP TABLE "ConsumptionPlans";""");
}
