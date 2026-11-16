CREATE SCHEMA IF NOT EXISTS shop;
CREATE TABLE shop.staff_permission(
    shop_id integer NOT NULL,
    user_id uuid NOT NULL REFERENCES dbo.ShopStaff(GlobalPersonId) ON DELETE CASCADE,
    permission varchar(32) NOT NULL CHECK (permission IN ('pos.refund','pos.price_override','pos.close')),
    granted_by uuid NOT NULL,
    granted_at timestamptz NOT NULL DEFAULT CURRENT_TIMESTAMP,
    PRIMARY KEY (shop_id,user_id,permission)
);
