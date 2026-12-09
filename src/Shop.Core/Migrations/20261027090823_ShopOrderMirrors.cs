using System;
using Microsoft.EntityFrameworkCore.Migrations;
using Npgsql.EntityFrameworkCore.PostgreSQL.Metadata;

#nullable disable

namespace Shop.API.Migrations
{
    /// <inheritdoc />
    public partial class ShopOrderMirrors : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "cash_collections",
                columns: table => new
                {
                    Id = table.Column<long>(type: "bigint", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    CollectionKey = table.Column<Guid>(type: "uuid", nullable: false),
                    PlatformOrderGroupKey = table.Column<Guid>(type: "uuid", nullable: false),
                    PlatformShopOrderKey = table.Column<Guid>(type: "uuid", nullable: false),
                    Amount = table.Column<decimal>(type: "numeric", nullable: false),
                    CollectedByGlobalPersonId = table.Column<Guid>(type: "uuid", nullable: false),
                    CollectedOnUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    ReconciliationStatus = table.Column<int>(type: "integer", nullable: false),
                    CreatedOnUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_cash_collections", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "payment_allocation_mirrors",
                columns: table => new
                {
                    Id = table.Column<long>(type: "bigint", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    AllocationKey = table.Column<Guid>(type: "uuid", nullable: false),
                    PlatformPaymentKey = table.Column<Guid>(type: "uuid", nullable: false),
                    PlatformOrderGroupKey = table.Column<Guid>(type: "uuid", nullable: false),
                    PlatformShopOrderKey = table.Column<Guid>(type: "uuid", nullable: false),
                    Amount = table.Column<decimal>(type: "numeric", nullable: false),
                    PaymentStatus = table.Column<int>(type: "integer", nullable: false),
                    PlatformCreatedOnUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    SynchronizedOnUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_payment_allocation_mirrors", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "shop_orders",
                columns: table => new
                {
                    Id = table.Column<long>(type: "bigint", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    ShopOrderKey = table.Column<Guid>(type: "uuid", nullable: false),
                    PlatformOrderGroupKey = table.Column<Guid>(type: "uuid", nullable: false),
                    PlatformShopOrderKey = table.Column<Guid>(type: "uuid", nullable: false),
                    CustomerId = table.Column<Guid>(type: "uuid", nullable: true),
                    PayableAmount = table.Column<decimal>(type: "numeric", nullable: false),
                    OrderStatus = table.Column<int>(type: "integer", nullable: false),
                    PaymentStatus = table.Column<int>(type: "integer", nullable: false),
                    CreatedOnUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_shop_orders", x => x.Id);
                });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "cash_collections");

            migrationBuilder.DropTable(
                name: "payment_allocation_mirrors");

            migrationBuilder.DropTable(
                name: "shop_orders");
        }
    }
}
