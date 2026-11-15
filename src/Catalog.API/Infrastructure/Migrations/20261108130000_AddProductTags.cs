using Microsoft.EntityFrameworkCore.Migrations;
namespace eShop.Catalog.API.Infrastructure.Migrations;
public partial class AddProductTags : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
        =>migrationBuilder.Sql("ALTER TABLE public.\"Catalog\" ADD COLUMN IF NOT EXISTS \"Tags\" text[] NOT NULL DEFAULT '{}'::text[];");
    protected override void Down(MigrationBuilder migrationBuilder)
        =>migrationBuilder.DropColumn(name:"Tags",table:"Catalog");
}
