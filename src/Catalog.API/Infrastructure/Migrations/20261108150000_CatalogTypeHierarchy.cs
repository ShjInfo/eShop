using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
namespace eShop.Catalog.API.Infrastructure.Migrations;

[DbContext(typeof(CatalogContext))]
[Migration("20261108150000_CatalogTypeHierarchy")]
public sealed class CatalogTypeHierarchy:Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AddColumn<int>(name:"ParentId",table:"CatalogType",type:"integer",nullable:true);
        migrationBuilder.CreateIndex(name:"IX_CatalogType_ParentId",table:"CatalogType",column:"ParentId");
        migrationBuilder.AddForeignKey(name:"FK_CatalogType_CatalogType_ParentId",table:"CatalogType",column:"ParentId",principalTable:"CatalogType",principalColumn:"Id",onDelete:ReferentialAction.Restrict);
    }
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropForeignKey(name:"FK_CatalogType_CatalogType_ParentId",table:"CatalogType");
        migrationBuilder.DropIndex(name:"IX_CatalogType_ParentId",table:"CatalogType");
        migrationBuilder.DropColumn(name:"ParentId",table:"CatalogType");
    }
}
