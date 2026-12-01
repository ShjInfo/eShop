using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
namespace eShop.Catalog.API.Infrastructure.Migrations;

[DbContext(typeof(CatalogContext))]
[Migration("20261126160000_CatalogCategoryTemplateNavigation")]
public sealed class CatalogCategoryTemplateNavigation:Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AddColumn<int>(name:"NavigationRow",table:"CatalogType",type:"integer",nullable:true);
        migrationBuilder.AddColumn<int>(name:"NavigationColumn",table:"CatalogType",type:"integer",nullable:true);
        migrationBuilder.AddColumn<string>(name:"NavigationIcon",table:"CatalogType",type:"character varying(32)",maxLength:32,nullable:true);
    }
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropColumn(name:"NavigationRow",table:"CatalogType");
        migrationBuilder.DropColumn(name:"NavigationColumn",table:"CatalogType");
        migrationBuilder.DropColumn(name:"NavigationIcon",table:"CatalogType");
    }
}
