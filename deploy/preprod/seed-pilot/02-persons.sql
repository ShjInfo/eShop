BEGIN;

INSERT INTO dbo.person (personguid, username, email, passwordformatid, istaxexempt, active, deleted, star, issystemaccount, createdonutc, lastactivitydateutc)
SELECT '9d51c7e2-bdf8-45ac-957f-8b2b15836f33'::uuid, 'bob', 'pilot-bob@example.invalid', 0, false, true, false, 0, false, now(), now()
WHERE NOT EXISTS (SELECT 1 FROM dbo.person WHERE personguid = '9d51c7e2-bdf8-45ac-957f-8b2b15836f33'::uuid);

DO $$
DECLARE
    i int;
    uid uuid;
    uname text;
BEGIN
    FOR i IN 1..20 LOOP
        uid := ('00000000-0000-0000-0000-' || lpad(i::text, 12, '0'))::uuid;
        uname := 'pilot' || lpad(i::text, 2, '0');

        INSERT INTO dbo.person (personguid, username, email, passwordformatid, istaxexempt, active, deleted, star, issystemaccount, createdonutc, lastactivitydateutc)
        VALUES (uid, uname, uname || '@example.invalid', 0, false, true, false, 0, false, now(), now())
        ON CONFLICT (personguid) DO NOTHING;
    END LOOP;
END $$;

COMMIT;

SELECT count(*) AS pilot_persons FROM dbo.person WHERE username LIKE 'pilot%';
