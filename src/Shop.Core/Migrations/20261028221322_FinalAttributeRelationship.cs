using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Shop.API.Migrations
{
    /// <inheritdoc />
    public partial class FinalAttributeRelationship : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropForeignKey(
                name: "FK_product_attribute_values_product_attributes_ProductAttribu~1",
                table: "product_attribute_values");

            migrationBuilder.DropIndex(
                name: "IX_product_attribute_values_ProductAttributeId1",
                table: "product_attribute_values");

            migrationBuilder.DropColumn(
                name: "ProductAttributeId1",
                table: "product_attribute_values");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<long>(
                name: "ProductAttributeId1",
                table: "product_attribute_values",
                type: "bigint",
                nullable: true);

            migrationBuilder.CreateIndex(
                name: "IX_product_attribute_values_ProductAttributeId1",
                table: "product_attribute_values",
                column: "ProductAttributeId1");

            migrationBuilder.AddForeignKey(
                name: "FK_product_attribute_values_product_attributes_ProductAttribu~1",
                table: "product_attribute_values",
                column: "ProductAttributeId1",
                principalTable: "product_attributes",
                principalColumn: "Id");
        }
    }
}
