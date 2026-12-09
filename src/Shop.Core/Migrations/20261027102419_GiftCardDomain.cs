using System;
using Microsoft.EntityFrameworkCore.Migrations;
using Npgsql.EntityFrameworkCore.PostgreSQL.Metadata;

#nullable disable

namespace Shop.API.Migrations
{
    /// <inheritdoc />
    public partial class GiftCardDomain : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "gift_cards",
                columns: table => new
                {
                    Id = table.Column<long>(type: "bigint", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    GiftCardKey = table.Column<Guid>(type: "uuid", nullable: false),
                    ShopId = table.Column<Guid>(type: "uuid", nullable: false),
                    PurchasedOrderGroupKey = table.Column<Guid>(type: "uuid", nullable: true),
                    PurchasedShopOrderKey = table.Column<Guid>(type: "uuid", nullable: true),
                    PurchasedOrderItemKey = table.Column<Guid>(type: "uuid", nullable: true),
                    GiftCardType = table.Column<int>(type: "integer", nullable: false),
                    OriginalAmount = table.Column<decimal>(type: "numeric", nullable: false),
                    UsedAmount = table.Column<decimal>(type: "numeric", nullable: false),
                    RemainingAmount = table.Column<decimal>(type: "numeric", nullable: false),
                    CouponCodeHash = table.Column<string>(type: "text", nullable: false),
                    Status = table.Column<int>(type: "integer", nullable: false),
                    RecipientName = table.Column<string>(type: "text", nullable: true),
                    RecipientEmail = table.Column<string>(type: "text", nullable: true),
                    SenderName = table.Column<string>(type: "text", nullable: true),
                    SenderEmail = table.Column<string>(type: "text", nullable: true),
                    Message = table.Column<string>(type: "text", nullable: true),
                    IsRecipientNotified = table.Column<bool>(type: "boolean", nullable: false),
                    ActivatedOnUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    ExpiresOnUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    CreatedOnUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_gift_cards", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "gift_card_usage_history",
                columns: table => new
                {
                    Id = table.Column<long>(type: "bigint", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    GiftCardId = table.Column<long>(type: "bigint", nullable: false),
                    OrderGroupKey = table.Column<Guid>(type: "uuid", nullable: false),
                    ShopOrderKey = table.Column<Guid>(type: "uuid", nullable: false),
                    UsedAmount = table.Column<decimal>(type: "numeric", nullable: false),
                    IdempotencyKey = table.Column<string>(type: "text", nullable: false),
                    CreatedOnUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_gift_card_usage_history", x => x.Id);
                    table.ForeignKey(
                        name: "FK_gift_card_usage_history_gift_cards_GiftCardId",
                        column: x => x.GiftCardId,
                        principalTable: "gift_cards",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "IX_gift_card_usage_history_GiftCardId",
                table: "gift_card_usage_history",
                column: "GiftCardId");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "gift_card_usage_history");

            migrationBuilder.DropTable(
                name: "gift_cards");
        }
    }
}
