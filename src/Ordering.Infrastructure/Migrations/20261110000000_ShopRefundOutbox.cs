using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace eShop.Ordering.Infrastructure.Migrations;

[DbContext(typeof(OrderingContext))]
[Migration("20261110000000_ShopRefundOutbox")]
public sealed class ShopRefundOutbox : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder) => migrationBuilder.Sql("""
        CREATE TABLE ordering.shop_refund_outbox(
            refund_key uuid PRIMARY KEY,
            shop_key uuid NOT NULL,
            payload text NOT NULL,
            next_attempt timestamptz NOT NULL DEFAULT CURRENT_TIMESTAMP,
            delivered_on timestamptz,
            attempts int NOT NULL DEFAULT 0
        );
        CREATE INDEX ix_shop_refund_outbox_pending
            ON ordering.shop_refund_outbox(next_attempt) WHERE delivered_on IS NULL;
        """);

    protected override void Down(MigrationBuilder migrationBuilder) =>
        migrationBuilder.Sql("DROP TABLE ordering.shop_refund_outbox");
}
