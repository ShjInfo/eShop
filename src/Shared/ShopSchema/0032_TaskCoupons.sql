ALTER TABLE dbo.ShopCouponClaimRule
    ADD COLUMN TotalLimit integer NOT NULL DEFAULT 0 CHECK(TotalLimit>=0),
    ADD COLUMN IssuedCount integer NOT NULL DEFAULT 0 CHECK(IssuedCount>=0),
    ADD COLUMN Stackable boolean NOT NULL DEFAULT false;
UPDATE dbo.ShopCouponClaimRule r SET IssuedCount=(SELECT count(*) FROM dbo.ShopCouponGrant g WHERE g.CouponId=r.CouponId);

CREATE TABLE dbo.ShopTask(
    Id bigint GENERATED ALWAYS AS IDENTITY PRIMARY KEY,
    Code varchar(40) NOT NULL UNIQUE,
    Name varchar(100) NOT NULL,
    Kind text NOT NULL CHECK(Kind IN ('sign_in','first_order','review','invite','order_count','spend_amount')),
    Threshold numeric(18,4) NOT NULL CHECK(Threshold>0),
    Period text NOT NULL CHECK(Period IN ('once','daily','weekly','monthly')),
    CouponId bigint NOT NULL REFERENCES dbo.ShopCouponClaimRule(CouponId),
    Enabled boolean NOT NULL DEFAULT true,
    CHECK(Kind<>'first_order' OR (Period='once' AND Threshold=1))
);
ALTER TABLE dbo.ShopCouponGrant ADD COLUMN SourceTaskId bigint REFERENCES dbo.ShopTask(Id);
CREATE TABLE dbo.ShopTaskEvent(
    Kind text NOT NULL, EventKey text NOT NULL, PersonId uuid NOT NULL,
    OccurredOnUtc timestamptz NOT NULL, Amount numeric(18,4) NOT NULL CHECK(Amount>=0),
    PRIMARY KEY(Kind,EventKey)
);
CREATE TABLE dbo.ShopTaskProgress(
    PersonId uuid NOT NULL, TaskId bigint NOT NULL REFERENCES dbo.ShopTask(Id), PeriodKey date NOT NULL,
    Progress numeric(18,4) NOT NULL DEFAULT 0,
    CompletedOnUtc timestamptz, GrantKey uuid UNIQUE REFERENCES dbo.ShopCouponGrant(GrantKey),
    PRIMARY KEY(PersonId,TaskId,PeriodKey),
    CHECK((CompletedOnUtc IS NULL)=(GrantKey IS NULL))
);

CREATE FUNCTION dbo.shop_task_period(p_period text,p_at timestamptz) RETURNS date LANGUAGE sql STABLE AS $$
    SELECT CASE p_period WHEN 'once' THEN DATE '2000-01-01'
        WHEN 'daily' THEN (p_at AT TIME ZONE 'Asia/Shanghai')::date
        WHEN 'weekly' THEN date_trunc('week',p_at AT TIME ZONE 'Asia/Shanghai')::date
        WHEN 'monthly' THEN date_trunc('month',p_at AT TIME ZONE 'Asia/Shanghai')::date END;
$$;

CREATE FUNCTION dbo.shop_task_event(p_kind text,p_key text,p_person uuid,p_at timestamptz,p_amount numeric)
RETURNS void LANGUAGE plpgsql AS $$
DECLARE
    v_task record;
    v_shop integer;
    v_period date;
    v_progress numeric;
    v_grant uuid;
    v_first boolean;
BEGIN
    IF p_person IS NULL THEN RETURN; END IF;
    SELECT GlobalShopId INTO v_shop FROM dbo.ShopInstance WHERE Id=1;
    IF COALESCE(v_shop,0)<=0 THEN RETURN; END IF;
    -- Serialize the same customer before evaluating first-order and per-person quota.
    PERFORM pg_advisory_xact_lock(hashtextextended(p_person::text,751028932));
    INSERT INTO dbo.ShopTaskEvent VALUES(p_kind,p_key,p_person,p_at,p_amount) ON CONFLICT DO NOTHING;
    IF NOT FOUND THEN RETURN; END IF;
    v_first := p_kind='payment' AND NOT EXISTS(
        SELECT 1 FROM dbo.ShopOrder WHERE GlobalPersonId=p_person AND PaymentStatus=2 AND ShopOrderKey::text<>p_key);
    FOR v_task IN SELECT * FROM dbo.ShopTask WHERE Enabled AND
        (Kind=p_kind OR (p_kind='payment' AND (Kind IN ('order_count','spend_amount') OR (Kind='first_order' AND v_first))))
        ORDER BY CouponId,Id
    LOOP
        v_period := dbo.shop_task_period(v_task.Period,p_at);
        INSERT INTO dbo.ShopTaskProgress(PersonId,TaskId,PeriodKey,Progress)
        VALUES(p_person,v_task.Id,v_period,CASE WHEN v_task.Kind='spend_amount' THEN p_amount ELSE 1 END)
        ON CONFLICT(PersonId,TaskId,PeriodKey) DO UPDATE SET Progress=dbo.ShopTaskProgress.Progress+EXCLUDED.Progress
        WHERE dbo.ShopTaskProgress.CompletedOnUtc IS NULL RETURNING Progress INTO v_progress;
        IF NOT FOUND OR v_progress<v_task.Threshold THEN CONTINUE; END IF;

        PERFORM 1 FROM dbo.ShopCouponClaimRule WHERE CouponId=v_task.CouponId FOR UPDATE;
        UPDATE dbo.ShopCouponClaimRule r SET IssuedCount=r.IssuedCount+1 FROM dbo.ShopCoupon c
        WHERE r.CouponId=v_task.CouponId AND c.Id=r.CouponId AND c.Enabled
          AND (r.AllowedShopId IS NULL OR r.AllowedShopId=v_shop)
          AND p_at>=r.StartsOnUtc AND p_at<r.ExpiresOnUtc
          AND (r.TotalLimit=0 OR r.IssuedCount<r.TotalLimit)
          AND (SELECT count(*) FROM dbo.ShopCouponGrant g WHERE g.CouponId=r.CouponId AND g.PersonId=p_person)<r.ClaimLimit;
        IF NOT FOUND THEN CONTINUE; END IF;
        INSERT INTO dbo.ShopCouponGrant(RequestKey,CouponId,PersonId,ShopId,SourceTaskId)
        VALUES(gen_random_uuid(),v_task.CouponId,p_person,v_shop,v_task.Id) RETURNING GrantKey INTO v_grant;
        UPDATE dbo.ShopTaskProgress SET CompletedOnUtc=p_at,GrantKey=v_grant
        WHERE PersonId=p_person AND TaskId=v_task.Id AND PeriodKey=v_period;
    END LOOP;
END;
$$;

CREATE TABLE dbo.ShopTaskInviteCode(
    Inviter uuid PRIMARY KEY,
    Code uuid NOT NULL UNIQUE DEFAULT gen_random_uuid()
);
CREATE TABLE dbo.ShopTaskReferral(
    Invitee uuid PRIMARY KEY, Inviter uuid NOT NULL REFERENCES dbo.ShopTaskInviteCode(Inviter),
    BoundOnUtc timestamptz NOT NULL DEFAULT CURRENT_TIMESTAMP,
    CHECK(Invitee<>Inviter)
);
CREATE FUNCTION dbo.shop_task_payment(p_order bigint,p_at timestamptz) RETURNS void LANGUAGE plpgsql AS $$
DECLARE
    v_order record;
    v_inviter uuid;
BEGIN
    SELECT ShopOrderKey,GlobalPersonId,PayableAmount INTO STRICT v_order FROM dbo.ShopOrder WHERE Id=p_order;
    IF v_order.GlobalPersonId IS NULL THEN RETURN; END IF;
    PERFORM dbo.shop_task_event('payment',v_order.ShopOrderKey::text,v_order.GlobalPersonId,p_at,v_order.PayableAmount);
    SELECT Inviter INTO v_inviter FROM dbo.ShopTaskReferral WHERE Invitee=v_order.GlobalPersonId;
    IF v_inviter IS NOT NULL THEN
        PERFORM dbo.shop_task_event('invite',v_order.GlobalPersonId::text,v_inviter,p_at,0);
    END IF;
END;
$$;
