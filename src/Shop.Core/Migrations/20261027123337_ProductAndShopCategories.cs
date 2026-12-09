using System;
using Microsoft.EntityFrameworkCore.Migrations;
using Npgsql.EntityFrameworkCore.PostgreSQL.Metadata;

#nullable disable

namespace Shop.API.Migrations
{
    /// <inheritdoc />
    public partial class ProductAndShopCategories : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<long>(
                name: "ShopCategoryId",
                table: "shops",
                type: "bigint",
                nullable: true);

            migrationBuilder.CreateTable(
                name: "categories",
                columns: table => new
                {
                    Id = table.Column<long>(type: "bigint", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    CategoryKey = table.Column<Guid>(type: "uuid", nullable: false),
                    Name = table.Column<string>(type: "text", nullable: false),
                    Description = table.Column<string>(type: "text", nullable: true),
                    ParentCategoryId = table.Column<long>(type: "bigint", nullable: true),
                    ShopId = table.Column<Guid>(type: "uuid", nullable: true),
                    IsPlatformTemplate = table.Column<bool>(type: "boolean", nullable: false),
                    Published = table.Column<bool>(type: "boolean", nullable: false),
                    IsDeleted = table.Column<bool>(type: "boolean", nullable: false),
                    DisplayOrder = table.Column<int>(type: "integer", nullable: false),
                    ShowOnHomePage = table.Column<bool>(type: "boolean", nullable: false),
                    IncludeInTopMenu = table.Column<bool>(type: "boolean", nullable: false),
                    MetaKeywords = table.Column<string>(type: "text", nullable: true),
                    MetaDescription = table.Column<string>(type: "text", nullable: true),
                    MetaTitle = table.Column<string>(type: "text", nullable: true),
                    CreatedOnUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    UpdatedOnUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_categories", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "product_category_mappings",
                columns: table => new
                {
                    Id = table.Column<long>(type: "bigint", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    ProductKey = table.Column<Guid>(type: "uuid", nullable: false),
                    CategoryKey = table.Column<Guid>(type: "uuid", nullable: false),
                    IsFeaturedProduct = table.Column<bool>(type: "boolean", nullable: false),
                    DisplayOrder = table.Column<int>(type: "integer", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_product_category_mappings", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "shop_categories",
                columns: table => new
                {
                    Id = table.Column<long>(type: "bigint", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    CategoryKey = table.Column<Guid>(type: "uuid", nullable: false),
                    Name = table.Column<string>(type: "text", nullable: false),
                    Description = table.Column<string>(type: "text", nullable: true),
                    ParentCategoryId = table.Column<long>(type: "bigint", nullable: true),
                    PictureId = table.Column<long>(type: "bigint", nullable: true),
                    Published = table.Column<bool>(type: "boolean", nullable: false),
                    IsDeleted = table.Column<bool>(type: "boolean", nullable: false),
                    DisplayOrder = table.Column<int>(type: "integer", nullable: false),
                    CreatedOnUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    UpdatedOnUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_shop_categories", x => x.Id);
                });

            migrationBuilder.CreateIndex(
                name: "IX_shops_ShopCategoryId",
                table: "shops",
                column: "ShopCategoryId");

            migrationBuilder.CreateIndex(
                name: "IX_product_category_mappings_ProductKey_CategoryKey",
                table: "product_category_mappings",
                columns: new[] { "ProductKey", "CategoryKey" },
                unique: true);

            migrationBuilder.AddForeignKey(
                name: "FK_shops_shop_categories_ShopCategoryId",
                table: "shops",
                column: "ShopCategoryId",
                principalTable: "shop_categories",
                principalColumn: "Id",
                onDelete: ReferentialAction.SetNull);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropForeignKey(
                name: "FK_shops_shop_categories_ShopCategoryId",
                table: "shops");

            migrationBuilder.DropTable(
                name: "categories");

            migrationBuilder.DropTable(
                name: "product_category_mappings");

            migrationBuilder.DropTable(
                name: "shop_categories");

            migrationBuilder.DropIndex(
                name: "IX_shops_ShopCategoryId",
                table: "shops");

            migrationBuilder.DropColumn(
                name: "ShopCategoryId",
                table: "shops");
        }
    }
}
