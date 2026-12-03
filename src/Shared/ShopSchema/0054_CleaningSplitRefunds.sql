ALTER TABLE dbo.CleaningRefund ADD COLUMN BookingOrderId bigint REFERENCES dbo.CleaningBooking(OrderId);
UPDATE dbo.CleaningRefund SET BookingOrderId=OrderId;
ALTER TABLE dbo.CleaningRefund ALTER COLUMN BookingOrderId SET NOT NULL;
ALTER TABLE dbo.CleaningRefund DROP CONSTRAINT cleaningrefund_orderid_fkey;
ALTER TABLE dbo.CleaningRefund ADD CONSTRAINT FK_CleaningRefund_PaymentOrder FOREIGN KEY(OrderId) REFERENCES dbo.ShopOrder(Id);
ALTER TABLE dbo.CleaningRefund DROP CONSTRAINT cleaningrefund_disputeid_key;
CREATE INDEX IX_CleaningRefund_Dispute ON dbo.CleaningRefund(DisputeId);
CREATE INDEX IX_CleaningRefund_Booking ON dbo.CleaningRefund(BookingOrderId);
