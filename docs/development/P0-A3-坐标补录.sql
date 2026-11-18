\set ON_ERROR_STOP on
\if :{?apply}
\else
  \set apply false
\endif

BEGIN;
CREATE TEMP TABLE geo_input (
    shopid integer PRIMARY KEY,
    latitude double precision NOT NULL CHECK (latitude BETWEEN -90 AND 90),
    longitude double precision NOT NULL CHECK (longitude BETWEEN -180 AND 180),
    CHECK (latitude <> 0 OR longitude <> 0)
) ON COMMIT DROP;

-- 在本地副本录入人工核实的 WGS84 坐标，先 dry-run，再明确指定 apply=true。
-- INSERT INTO geo_input VALUES (123, 31.2304, 121.4737);

-- Match directory ordering and retain stores without a linked application.
CREATE TEMP VIEW geo_audit AS
SELECT s.Id AS "shopId", s.Name AS name,
    COALESCE(NULLIF(TRIM(CONCAT(a.City,' ',a.Address1,' ',a.Address2)),''),'地址未填写') AS address,
    COALESCE(l.Latitude BETWEEN -90 AND 90 AND l.Longitude BETWEEN -180 AND 180
        AND (l.Latitude<>0 OR l.Longitude<>0),false) AS "hasGeo",
    l.Id AS applicationid,
    CASE WHEN l.Id IS NULL THEN 'no_application'
         WHEN l.Status<>2 THEN 'not_enabled'
         WHEN l.Latitude BETWEEN -90 AND 90 AND l.Longitude BETWEEN -180 AND 180
            AND (l.Latitude<>0 OR l.Longitude<>0) THEN 'already_located'
         WHEN i.shopid IS NOT NULL THEN 'ready_to_backfill'
         ELSE 'needs_coordinates' END AS action
FROM dbo.Shop s
LEFT JOIN dbo.Address a ON a.Id=s.AddressId
LEFT JOIN LATERAL (
    SELECT x.Id,x.Status,x.Latitude,x.Longitude FROM dbo.ShopApplication x WHERE x.ShopId=s.Id
    ORDER BY x.CreatedOnUtc DESC,x.Id DESC LIMIT 1
) l ON true
LEFT JOIN geo_input i ON i.shopid=s.Id;

SELECT action,count(*) AS count FROM geo_audit GROUP BY action ORDER BY action;
SELECT "shopId",name,address,"hasGeo",applicationid,action FROM geo_audit ORDER BY "shopId";
-- Also surface supplied IDs that do not match any shop.
SELECT i.shopid AS "unknownShopId" FROM geo_input i LEFT JOIN dbo.Shop s ON s.Id=i.shopid WHERE s.Id IS NULL;

\if :apply
    UPDATE dbo.ShopApplication a
    SET Latitude=i.latitude, Longitude=i.longitude
    FROM geo_audit g JOIN geo_input i ON i.shopid=g."shopId"
    WHERE a.Id=g.applicationid AND g.action='ready_to_backfill' AND a.Status=2
      AND NOT COALESCE(a.Latitude BETWEEN -90 AND 90 AND a.Longitude BETWEEN -180 AND 180
          AND (a.Latitude<>0 OR a.Longitude<>0),false)
    RETURNING a.ShopId AS "shopId",a.Id AS applicationid;
    COMMIT;
\else
    ROLLBACK;
\endif
