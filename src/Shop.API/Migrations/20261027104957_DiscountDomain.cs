using System;
using Microsoft.EntityFrameworkCore.Migrations;
using Npgsql.EntityFrameworkCore.PostgreSQL.Metadata;

#nullable disable

namespace Shop.API.Migrations
{
    /// <inheritdoc />
    public partial class DiscountDomain : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "discounts",
                columns: table => new
                {
                    Id = table.Column<long>(type: "bigint", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    Name = table.Column<string>(type: "text", nullable: false),
                    DiscountTypeId = table.Column<int>(type: "integer", nullable: false),
                    UsePercentage = table.Column<bool>(type: "boolean", nullable: false),
                    DiscountPercentage = table.Column<decimal>(type: "numeric", nullable: false),
                    DiscountAmount = table.Column<decimal>(type: "numeric", nullable: false),
                    StartDateUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    EndDateUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    RequiresCouponCode = table.Column<bool>(type: "boolean", nullable: false),
                    CouponCode = table.Column<string>(type: "text", nullable: true),
                    DiscountLimitationId = table.Column<int>(type: "integer", nullable: false),
                    LimitationTimes = table.Column<int>(type: "integer", nullable: false),
                    ShopId = table.Column<Guid>(type: "uuid", nullable: true),
                    Published = table.Column<bool>(type: "boolean", nullable: false),
                    CreatedOnUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_discounts", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "discount_category_rules",
                columns: table => new
                {
                    Id = table.Column<long>(type: "bigint", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    DiscountId = table.Column<long>(type: "bigint", nullable: false),
                    CategoryKey = table.Column<Guid>(type: "uuid", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_discount_category_rules", x => x.Id);
                    table.ForeignKey(
                        name: "FK_discount_category_rules_discounts_DiscountId",
                        column: x => x.DiscountId,
                        principalTable: "discounts",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "discount_product_rules",
                columns: table => new
                {
                    Id = table.Column<long>(type: "bigint", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    DiscountId = table.Column<long>(type: "bigint", nullable: false),
                    ProductKey = table.Column<Guid>(type: "uuid", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_discount_product_rules", x => x.Id);
                    table.ForeignKey(
                        name: "FK_discount_product_rules_discounts_DiscountId",
                        column: x => x.DiscountId,
                        principalTable: "discounts",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "discount_requirements",
                columns: table => new
                {
                    Id = table.Column<long>(type: "bigint", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    DiscountId = table.Column<long>(type: "bigint", nullable: false),
                    RuleSystemName = table.Column<string>(type: "text", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_discount_requirements", x => x.Id);
                    table.ForeignKey(
                        name: "FK_discount_requirements_discounts_DiscountId",
                        column: x => x.DiscountId,
                        principalTable: "discounts",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "discount_usage_history",
                columns: table => new
                {
                    Id = table.Column<long>(type: "bigint", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    DiscountId = table.Column<long>(type: "bigint", nullable: false),
                    OrderGroupKey = table.Column<Guid>(type: "uuid", nullable: true),
                    ShopOrderKey = table.Column<Guid>(type: "uuid", nullable: true),
                    CustomerId = table.Column<Guid>(type: "uuid", nullable: true),
                    IdempotencyKey = table.Column<string>(type: "text", nullable: false),
                    CreatedOnUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_discount_usage_history", x => x.Id);
                    table.ForeignKey(
                        name: "FK_discount_usage_history_discounts_DiscountId",
                        column: x => x.DiscountId,
                        principalTable: "discounts",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "IX_discount_category_rules_DiscountId",
                table: "discount_category_rules",
                column: "DiscountId");

            migrationBuilder.CreateIndex(
                name: "IX_discount_product_rules_DiscountId",
                table: "discount_product_rules",
                column: "DiscountId");

            migrationBuilder.CreateIndex(
                name: "IX_discount_requirements_DiscountId",
                table: "discount_requirements",
                column: "DiscountId");

            migrationBuilder.CreateIndex(
                name: "IX_discount_usage_history_DiscountId",
                table: "discount_usage_history",
                column: "DiscountId");

            migrationBuilder.CreateIndex(
                name: "IX_discount_usage_history_IdempotencyKey",
                table: "discount_usage_history",
                column: "IdempotencyKey",
                unique: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "discount_category_rules");

            migrationBuilder.DropTable(
                name: "discount_product_rules");

            migrationBuilder.DropTable(
                name: "discount_requirements");

            migrationBuilder.DropTable(
                name: "discount_usage_history");

            migrationBuilder.DropTable(
                name: "discounts");
        }
    }
}
