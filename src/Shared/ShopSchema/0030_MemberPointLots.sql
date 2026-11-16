CREATE TABLE dbo.MemberPointLot(
    Id bigint GENERATED ALWAYS AS IDENTITY PRIMARY KEY,
    AccountId bigint NOT NULL REFERENCES dbo.MemberPointAccount(Id),
    EventKey uuid UNIQUE REFERENCES dbo.MemberPointTransaction(EventKey),
    GrantedOnUtc timestamptz NOT NULL,
    ExpiresOnUtc timestamptz NOT NULL,
    Remaining bigint NOT NULL CHECK (Remaining>=0),
    Expired bigint NOT NULL DEFAULT 0 CHECK (Expired>=0),
    ExpiredOnUtc timestamptz
);
CREATE INDEX IX_MemberPointLot_Expiry ON dbo.MemberPointLot(AccountId,ExpiresOnUtc,Id) WHERE Remaining>0;

-- Keep balances brought forward by older clients. Existing debt is retained.
INSERT INTO dbo.MemberPointLot(AccountId,GrantedOnUtc,ExpiresOnUtc,Remaining)
SELECT Id,CURRENT_TIMESTAMP,CURRENT_TIMESTAMP+interval '365 days',Balance FROM dbo.MemberPointAccount WHERE Balance>0;

CREATE FUNCTION dbo.member_point_expire(p_account bigint) RETURNS bigint LANGUAGE plpgsql AS $$
DECLARE
    v_balance bigint;
    v_expired bigint;
BEGIN
    SELECT Balance INTO STRICT v_balance FROM dbo.MemberPointAccount WHERE Id=p_account FOR UPDATE;
    WITH due AS (
        UPDATE dbo.MemberPointLot SET Expired=Remaining,Remaining=0,ExpiredOnUtc=statement_timestamp()
        WHERE AccountId=p_account AND Remaining>0 AND ExpiresOnUtc<=statement_timestamp()
        RETURNING Expired
    )
    SELECT COALESCE(sum(Expired),0) INTO v_expired FROM due;
    IF v_expired>0 THEN
        UPDATE dbo.MemberPointAccount SET Balance=Balance-v_expired WHERE Id=p_account RETURNING Balance INTO v_balance;
    END IF;
    RETURN v_balance;
END;
$$;

CREATE FUNCTION dbo.member_point_post(p_account bigint,p_order bigint,p_event uuid,p_earned bigint,p_redeemed bigint)
RETURNS boolean LANGUAGE plpgsql AS $$
DECLARE
    v_balance bigint;
    v_change bigint := p_earned-p_redeemed;
    v_take bigint;
    v_lot record;
BEGIN
    IF p_earned=0 AND p_redeemed=0 THEN RETURN true; END IF;
    v_balance := dbo.member_point_expire(p_account);
    IF EXISTS (SELECT 1 FROM dbo.MemberPointTransaction WHERE EventKey=p_event AND AccountId=p_account
        AND ShopOrderId=p_order AND Earned=p_earned AND Redeemed=p_redeemed) THEN RETURN true; END IF;
    IF p_redeemed>0 AND v_balance<p_redeemed THEN RETURN false; END IF;

    UPDATE dbo.MemberPointAccount SET Balance=Balance+v_change WHERE Id=p_account
        AND (p_redeemed<=0 OR Balance>=p_redeemed);
    IF NOT FOUND THEN RETURN false; END IF;
    INSERT INTO dbo.MemberPointTransaction(AccountId,ShopOrderId,EventKey,Earned,Redeemed)
    VALUES(p_account,p_order,p_event,p_earned,p_redeemed);

    -- Spend the gross redemption first, even when the same order also earns points.
    v_take := GREATEST(0,p_redeemed)+GREATEST(0,-p_earned);
    FOR v_lot IN SELECT Id,Remaining FROM dbo.MemberPointLot
        WHERE AccountId=p_account AND Remaining>0 ORDER BY ExpiresOnUtc,Id
    LOOP
        EXIT WHEN v_take=0;
        UPDATE dbo.MemberPointLot SET Remaining=Remaining-LEAST(v_take,v_lot.Remaining) WHERE Id=v_lot.Id;
        v_take := GREATEST(0,v_take-v_lot.Remaining);
    END LOOP;

    -- A refund may create debt. New credits first pay down that debt.
    IF GREATEST(0,v_balance+v_change)>GREATEST(0,v_balance-GREATEST(0,p_redeemed)-GREATEST(0,-p_earned)) THEN
        INSERT INTO dbo.MemberPointLot(AccountId,EventKey,GrantedOnUtc,ExpiresOnUtc,Remaining)
        VALUES(p_account,p_event,statement_timestamp(),statement_timestamp()+interval '365 days',
            GREATEST(0,v_balance+v_change)-GREATEST(0,v_balance-GREATEST(0,p_redeemed)-GREATEST(0,-p_earned)));
    END IF;
    RETURN true;
END;
$$;

CREATE FUNCTION dbo.member_point_available(p_account bigint) RETURNS bigint LANGUAGE sql STABLE AS $$
    SELECT a.Balance-COALESCE((
        SELECT sum(l.Remaining)::bigint FROM dbo.MemberPointLot l
        WHERE l.AccountId=a.Id AND l.Remaining>0 AND l.ExpiresOnUtc<=statement_timestamp()
    ),0) FROM dbo.MemberPointAccount a WHERE a.Id=p_account;
$$;

CREATE TABLE dbo.OnlinePointRedemption(
    ShopOrderId bigint PRIMARY KEY REFERENCES dbo.ShopOrder(Id),
    AccountId bigint NOT NULL REFERENCES dbo.MemberPointAccount(Id),
    Points bigint NOT NULL CHECK (Points>0),
    Restored bigint NOT NULL DEFAULT 0 CHECK (Restored>=0 AND Restored<=Points)
);
