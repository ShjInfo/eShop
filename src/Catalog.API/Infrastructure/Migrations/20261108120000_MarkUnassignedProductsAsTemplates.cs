using Microsoft.EntityFrameworkCore.Migrations;

namespace eShop.Catalog.API.Infrastructure.Migrations;

public partial class MarkUnassignedProductsAsTemplates : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        // Idempotent because the same change can be applied to the existing local catalog first.
        migrationBuilder.Sql("""
            ALTER TABLE public."Catalog" ADD COLUMN IF NOT EXISTS "IsPlatformTemplate" boolean NOT NULL DEFAULT false;
            UPDATE public."Catalog" SET "IsPlatformTemplate"=true
            WHERE "ShopKey"='00000000-0000-0000-0000-000000000000'::uuid AND NOT "IsPlatformTemplate";
            """);
    }

    protected override void Down(MigrationBuilder migrationBuilder)
        => migrationBuilder.DropColumn(name:"IsPlatformTemplate",table:"Catalog");
}
