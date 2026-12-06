BEGIN;

DO $$
DECLARE
    i int;
    uid uuid;
    uname text;
BEGIN
    FOR i IN 1..20 LOOP
        uid := ('00000000-0000-0000-0000-' || lpad(i::text, 12, '0'))::uuid;
        uname := 'pilot' || lpad(i::text, 2, '0');

        INSERT INTO "AspNetUsers" (
            "Id", "UserName", "NormalizedUserName", "Email", "NormalizedEmail",
            "EmailConfirmed", "PasswordHash", "SecurityStamp", "ConcurrencyStamp",
            "PhoneNumberConfirmed", "TwoFactorEnabled", "LockoutEnabled",
            "AccessFailedCount", "Name", "LastName", "CardNumber", "SecurityNumber", "Expiration", "CardHolderName", "CardType", "RegisteredAt", "LastActivityAt")
        SELECT uid::text, uname, upper(uname), uname || '@example.invalid', upper(uname || '@example.invalid'),
            true, "PasswordHash", gen_random_uuid()::text, gen_random_uuid()::text,
            false, false, true, 0, '', '', '', '', '', '', 0, now(), now()
        FROM "AspNetUsers" WHERE "UserName" = 'bob';

        INSERT INTO "AspNetUserRoles" ("UserId", "RoleId")
        SELECT uid::text, r."Id" FROM "AspNetRoles" r WHERE r."Name" = 'Registered'
        ON CONFLICT DO NOTHING;

        INSERT INTO "AccountPersonBindings" ("UserId", "PersonGuid")
        VALUES (uid::text, uid)
        ON CONFLICT DO NOTHING;
    END LOOP;
END $$;

COMMIT;

SELECT count(*) AS pilot_accounts FROM "AspNetUsers" WHERE "UserName" LIKE 'pilot%';
