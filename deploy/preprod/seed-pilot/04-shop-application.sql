BEGIN;

INSERT INTO dbo.shopapplication
  (id, applicantsubject, name, contactname, phone, description, status,
   shopid, createdonutc, reviewedonutc, location, hostingmode, ownerglobalpersonid)
VALUES
  ('00000000-0000-0000-0000-000000000001',
   'b6bb0c3a-ce34-4a04-98c6-2c85c7c5845f',
   'WK19 预发布测试店', 'alice', 'Pilot R1', 'Pilot R1 预发布店铺', 2,
   1, now(), now(), '', 'platform',
   'b6bb0c3a-ce34-4a04-98c6-2c85c7c5845f')
ON CONFLICT DO NOTHING;

COMMIT;
