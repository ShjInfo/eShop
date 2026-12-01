-- Pre-checkout snapshots only. No funds, stock reservation, points redemption or sales posting.
CREATE TABLE dbo.PosCustomerCheckout (
    CheckoutKey uuid PRIMARY KEY,
    Actor uuid NOT NULL,
    Mode text NOT NULL CHECK(Mode IN ('local','platform')),
    ShiftId bigint NOT NULL REFERENCES dbo.PosShift(Id),
    TerminalId bigint NOT NULL REFERENCES dbo.PosTerminal(Id),
    PersonId uuid NOT NULL,
    MemberId bigint NOT NULL REFERENCES dbo.MemberPointAccount(Id),
    RequestHash text NOT NULL,
    Items jsonb NOT NULL CHECK(jsonb_typeof(Items)='array'),
    Subtotal numeric(18,4) NOT NULL CHECK(Subtotal>0),
    Discount numeric(18,4) NOT NULL CHECK(Discount>=0 AND Discount<Subtotal),
    Amount numeric(18,4) NOT NULL CHECK(Amount=Subtotal-Discount),
    State text NOT NULL DEFAULT 'PendingCustomer' CHECK(State IN ('PendingCustomer','CustomerConfirmed','CustomerReportedPaid','CustomerDeclined','Cancelled')),
    ReportedMethod text NULL CHECK(ReportedMethod IN ('WeChat','Alipay','Other')),
    ReportedReference varchar(80) NULL,
    ReportedOnUtc timestamp NULL,
    ReceiptReview text NULL CHECK(ReceiptReview IN ('Received','NotFound','AmountMismatch')),
    ReceiptReviewNote varchar(500) NULL,
    ReceiptReviewedBy uuid NULL,
    ReceiptReviewedOnUtc timestamp NULL,
    CreatedOnUtc timestamp NOT NULL DEFAULT(now() AT TIME ZONE 'UTC'),
    ExpiresOnUtc timestamp NOT NULL DEFAULT((now() AT TIME ZONE 'UTC')+interval '10 minutes'),
    DecidedOnUtc timestamp NULL,
    CHECK(ExpiresOnUtc>CreatedOnUtc)
);
CREATE INDEX IX_PosCustomerCheckout_Person ON dbo.PosCustomerCheckout(PersonId,CreatedOnUtc DESC);
CREATE INDEX IX_PosCustomerCheckout_Shift ON dbo.PosCustomerCheckout(ShiftId,Actor,CreatedOnUtc DESC);
