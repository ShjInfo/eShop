using System;
using Microsoft.EntityFrameworkCore.Migrations;
using Npgsql.EntityFrameworkCore.PostgreSQL.Metadata;

#nullable disable

namespace Shop.API.Migrations
{
    /// <inheritdoc />
    public partial class FixProductAttributeRelationship2 : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "checkout_attributes",
                columns: table => new
                {
                    Id = table.Column<long>(type: "bigint", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    Name = table.Column<string>(type: "text", nullable: false),
                    TextPrompt = table.Column<string>(type: "text", nullable: false),
                    ControlType = table.Column<string>(type: "text", nullable: false),
                    IsRequired = table.Column<bool>(type: "boolean", nullable: false),
                    ShippableProductRequired = table.Column<bool>(type: "boolean", nullable: false),
                    IsTaxExempt = table.Column<bool>(type: "boolean", nullable: false),
                    TaxCategoryId = table.Column<int>(type: "integer", nullable: true),
                    DisplayOrder = table.Column<int>(type: "integer", nullable: false),
                    IsEnabled = table.Column<bool>(type: "boolean", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_checkout_attributes", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "product_attribute_combinations",
                columns: table => new
                {
                    Id = table.Column<long>(type: "bigint", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    ProductKey = table.Column<Guid>(type: "uuid", nullable: false),
                    AttributesJson = table.Column<string>(type: "text", nullable: false),
                    OverriddenPrice = table.Column<decimal>(type: "numeric", nullable: true),
                    StockQuantity = table.Column<decimal>(type: "numeric", nullable: true),
                    Sku = table.Column<string>(type: "text", nullable: true),
                    IsEnabled = table.Column<bool>(type: "boolean", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_product_attribute_combinations", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "product_attributes",
                columns: table => new
                {
                    Id = table.Column<long>(type: "bigint", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    ProductKey = table.Column<Guid>(type: "uuid", nullable: false),
                    Name = table.Column<string>(type: "text", nullable: false),
                    DisplayOrder = table.Column<int>(type: "integer", nullable: false),
                    IsRequired = table.Column<bool>(type: "boolean", nullable: false),
                    IsEnabled = table.Column<bool>(type: "boolean", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_product_attributes", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "checkout_attribute_values",
                columns: table => new
                {
                    Id = table.Column<long>(type: "bigint", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    CheckoutAttributeId = table.Column<long>(type: "bigint", nullable: false),
                    Name = table.Column<string>(type: "text", nullable: false),
                    PriceAdjustment = table.Column<decimal>(type: "numeric", nullable: false),
                    WeightAdjustment = table.Column<decimal>(type: "numeric", nullable: false),
                    IsPreSelected = table.Column<bool>(type: "boolean", nullable: false),
                    DisplayOrder = table.Column<int>(type: "integer", nullable: false),
                    IsEnabled = table.Column<bool>(type: "boolean", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_checkout_attribute_values", x => x.Id);
                    table.ForeignKey(
                        name: "FK_checkout_attribute_values_checkout_attributes_CheckoutAttri~",
                        column: x => x.CheckoutAttributeId,
                        principalTable: "checkout_attributes",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "product_attribute_values",
                columns: table => new
                {
                    Id = table.Column<long>(type: "bigint", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    ProductAttributeId = table.Column<long>(type: "bigint", nullable: false),
                    Name = table.Column<string>(type: "text", nullable: false),
                    PriceAdjustment = table.Column<decimal>(type: "numeric", nullable: false),
                    WeightAdjustment = table.Column<decimal>(type: "numeric", nullable: false),
                    AssociatedProductKey = table.Column<Guid>(type: "uuid", nullable: true),
                    AssociatedQuantity = table.Column<int>(type: "integer", nullable: false),
                    IsPreSelected = table.Column<bool>(type: "boolean", nullable: false),
                    DisplayOrder = table.Column<int>(type: "integer", nullable: false),
                    IsEnabled = table.Column<bool>(type: "boolean", nullable: false),
                    ProductAttributeId1 = table.Column<long>(type: "bigint", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_product_attribute_values", x => x.Id);
                    table.ForeignKey(
                        name: "FK_product_attribute_values_product_attributes_ProductAttribut~",
                        column: x => x.ProductAttributeId,
                        principalTable: "product_attributes",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "FK_product_attribute_values_product_attributes_ProductAttribu~1",
                        column: x => x.ProductAttributeId1,
                        principalTable: "product_attributes",
                        principalColumn: "Id");
                });

            migrationBuilder.CreateIndex(
                name: "IX_checkout_attribute_values_CheckoutAttributeId",
                table: "checkout_attribute_values",
                column: "CheckoutAttributeId");

            migrationBuilder.CreateIndex(
                name: "IX_product_attribute_values_ProductAttributeId_Name",
                table: "product_attribute_values",
                columns: new[] { "ProductAttributeId", "Name" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_product_attribute_values_ProductAttributeId1",
                table: "product_attribute_values",
                column: "ProductAttributeId1");

            migrationBuilder.CreateIndex(
                name: "IX_product_attributes_ProductKey_Name",
                table: "product_attributes",
                columns: new[] { "ProductKey", "Name" },
                unique: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "checkout_attribute_values");

            migrationBuilder.DropTable(
                name: "product_attribute_combinations");

            migrationBuilder.DropTable(
                name: "product_attribute_values");

            migrationBuilder.DropTable(
                name: "checkout_attributes");

            migrationBuilder.DropTable(
                name: "product_attributes");
        }
    }
}
