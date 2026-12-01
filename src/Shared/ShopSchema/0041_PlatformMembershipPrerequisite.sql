-- Keep legacy balances and financial history. Block new unlinked marketing memberships.
ALTER TABLE dbo.PosCustomerCheckout ALTER COLUMN MemberId DROP NOT NULL;
CREATE FUNCTION dbo.require_platform_member_link() RETURNS trigger LANGUAGE plpgsql AS $$
BEGIN
    IF NEW.PersonId IS NULL AND (TG_OP='INSERT' OR OLD.PersonId IS NOT NULL) THEN
        RAISE EXCEPTION '本店会员必须关联平台会员身份，不能独立建档或解除关联';
    END IF;
    RETURN NEW;
END;
$$;
CREATE TRIGGER MemberPointAccount_PlatformPrerequisite BEFORE INSERT OR UPDATE OF PersonId
ON dbo.MemberPointAccount FOR EACH ROW EXECUTE FUNCTION dbo.require_platform_member_link();
