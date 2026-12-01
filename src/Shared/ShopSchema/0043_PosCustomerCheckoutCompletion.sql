-- Preserve existing previews. Only new snapshots carry enough data for posting.
ALTER TABLE dbo.PosCustomerCheckout
    ADD COLUMN CouponCode varchar(80) NULL,
    ADD COLUMN RedeemPoints bigint NOT NULL DEFAULT 0 CHECK(RedeemPoints>=0),
    ADD COLUMN SnapshotVersion smallint NOT NULL DEFAULT 0,
    ADD COLUMN CompletedOrderId bigint NULL UNIQUE REFERENCES dbo.ShopOrder(Id),
    ADD COLUMN CompletionHash text NULL,
    ADD COLUMN CompletedOnUtc timestamp NULL;
ALTER TABLE dbo.PosCustomerCheckout DROP CONSTRAINT poscustomercheckout_state_check;
ALTER TABLE dbo.PosCustomerCheckout ADD CONSTRAINT poscustomercheckout_state_check
    CHECK(State IN ('PendingCustomer','CustomerConfirmed','CustomerReportedPaid','CustomerDeclined','Cancelled','Completed'));
ALTER TABLE dbo.PosCustomerCheckout ADD CONSTRAINT poscustomercheckout_completed_check
    CHECK((State='Completed')=(CompletedOrderId IS NOT NULL AND CompletionHash IS NOT NULL AND CompletedOnUtc IS NOT NULL));
