ALTER TABLE dbo.ShopCouponClaimRule ADD COLUMN IssuanceEnabled boolean NOT NULL DEFAULT true;

-- Both the public-claim path and task allocator reserve quota by advancing this counter.
CREATE FUNCTION dbo.shop_coupon_guard_issuance() RETURNS trigger LANGUAGE plpgsql AS $$
BEGIN
    IF NEW.IssuedCount>OLD.IssuedCount AND NOT OLD.IssuanceEnabled THEN RETURN NULL; END IF;
    RETURN NEW;
END;
$$;
CREATE TRIGGER TR_ShopCouponGuardIssuance BEFORE UPDATE OF IssuedCount ON dbo.ShopCouponClaimRule
FOR EACH ROW EXECUTE FUNCTION dbo.shop_coupon_guard_issuance();

CREATE OR REPLACE FUNCTION dbo.shop_task_event(p_kind text,p_key text,p_person uuid,p_at timestamptz,p_amount numeric)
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
        ORDER BY CouponId,Id FOR SHARE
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
