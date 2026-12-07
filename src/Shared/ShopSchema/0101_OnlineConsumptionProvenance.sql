ALTER TABLE dbo.OnlineStockPayment ADD COLUMN IsSimulated boolean;
CREATE INDEX IX_ShopOrder_ConsumptionPerson ON dbo.ShopOrder(GlobalPersonId) WHERE GlobalPersonId IS NOT NULL;
