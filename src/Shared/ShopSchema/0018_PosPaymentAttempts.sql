CREATE TABLE dbo.PosPaymentAttempt (
    AttemptKey uuid PRIMARY KEY,
    ShopKey uuid NOT NULL,
    Actor uuid NOT NULL,
    IsOwner boolean NOT NULL,
    Mode text NOT NULL CHECK (Mode IN ('local','platform')),
    ShiftId bigint NOT NULL REFERENCES dbo.PosShift(Id),
    TerminalId bigint NOT NULL REFERENCES dbo.PosTerminal(Id),
    Channel text NOT NULL,
    Merchant text NOT NULL,
    ChannelOrder text NOT NULL,
    Currency text NOT NULL CHECK (Currency='CNY'),
    Amount numeric(18,4) NOT NULL CHECK (Amount>0),
    Checkout jsonb NOT NULL,
    RequestHash text NOT NULL,
    State text NOT NULL DEFAULT 'Pending' CHECK (State IN ('Pending','Failed','Confirmed','Posted')),
    ShopOrderId bigint UNIQUE REFERENCES dbo.ShopOrder(Id),
    UNIQUE(Channel,Merchant,ChannelOrder),
    CHECK ((State='Posted')=(ShopOrderId IS NOT NULL))
);
CREATE TABLE dbo.PosRefundRequest (
    RefundKey uuid PRIMARY KEY,
    AttemptKey uuid NOT NULL REFERENCES dbo.PosPaymentAttempt(AttemptKey),
    Actor uuid NOT NULL,
    IsOwner boolean NOT NULL,
    ChannelRefund text NOT NULL,
    Amount numeric(18,4) NOT NULL CHECK (Amount>0),
    ReturnInput jsonb NOT NULL,
    RequestHash text NOT NULL,
    State text NOT NULL DEFAULT 'Pending' CHECK (State IN ('Pending','Failed','Confirmed','Posted')),
    SalesReturnId bigint UNIQUE REFERENCES dbo.SalesReturn(Id),
    UNIQUE(AttemptKey,ChannelRefund),
    CHECK ((State='Posted')=(SalesReturnId IS NOT NULL))
);
CREATE TABLE dbo.PosPaymentEvent (
    Channel text NOT NULL,
    Merchant text NOT NULL,
    EventId text NOT NULL,
    AttemptKey uuid NOT NULL REFERENCES dbo.PosPaymentAttempt(AttemptKey),
    RefundKey uuid REFERENCES dbo.PosRefundRequest(RefundKey),
    RequestHash text NOT NULL,
    Outcome text NOT NULL CHECK (Outcome IN ('Pending','Failed','Succeeded')),
    ReceivedOnUtc timestamptz NOT NULL DEFAULT clock_timestamp(),
    PRIMARY KEY(Channel,Merchant,EventId)
);
ALTER TABLE dbo.PosPayment DROP CONSTRAINT PosPayment_Provider_check,
    ADD CONSTRAINT PosPayment_Provider_check CHECK (Provider IN ('Manual','Sandbox','External'));
