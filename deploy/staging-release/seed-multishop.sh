#!/usr/bin/env bash
set -euo pipefail
cd -- "$(dirname -- "${BASH_SOURCE[0]}")"
source .env

for i in 2 3; do
  owner_id=$((i + 1))
  if [ "$i" = 2 ]; then
    owner_guid='00000000-0000-0000-0000-000000000001'
    owner_name='pilot01'
    shop_key='22222222-2222-2222-2222-222222222222'
    sku="PILOT-G0${i}-001"
    name="G0${i} 抽纸一提（Release Shop ${i}）"
    price="1${i}.90"
  else
    owner_guid='00000000-0000-0000-0000-000000000002'
    owner_name='pilot02'
    shop_key='33333333-3333-3333-3333-333333333333'
    sku="PILOT-G0${i}-001"
    name="G0${i} 抽纸一提（Release Shop ${i}）"
    price="1${i}.90"
  fi
  db="wk19_shop_000000000${i}"

  if ! docker exec eshop-release-staging-postgres-1 psql -U wk19 -d postgres -Atc "select 1 from pg_database where datname='$db'" | grep -qx 1; then
    docker exec eshop-release-staging-postgres-1 createdb -U wk19 "$db"
  fi

  cat > "init-shop-${i}.json" <<JSON
{
  "Installation": {
    "ShopId": ${i},
    "ShopInstanceKey": "${shop_key}",
    "Name": "Release Shop ${i}",
    "OwnerGlobalPersonId": "${owner_guid}",
    "OwnerUsername": "${owner_name}",
    "PlatformStoreId": ${i},
    "PlatformUrl": "http://platform:8080",
    "IdentityUrl": "http://identity:8080",
    "Generation": "44444444-4444-4444-4444-44444444444${i}",
    "AgentKey": "release-multishop-${i}"
  },
  "ConnectionString": "Host=web;Database=${db};Username=wk19;Password=$DB_PASSWORD"
}
JSON

  docker run --rm --network eshop-release-staging_default -w /app \
    -v /home/wk19ops/release-staging/ShopHost.Runtime:/app \
    -v "/home/wk19ops/release-staging/init-shop-${i}.json:/tmp/init-shop.json:ro" \
    --entrypoint dotnet mcr.microsoft.com/dotnet/aspnet:10.0 \
    ShopHost.Runtime.dll --initialize /tmp/init-shop.json

  docker exec -i eshop-release-staging-postgres-1 psql -U wk19 -d "$db" -v ON_ERROR_STOP=1 <<SQL
BEGIN;
WITH p AS (
  INSERT INTO dbo.product (
    productkey, sourcetemplatekey, sourcetemplateversion, sku, gtin, name,
    shortdescription, fulldescription, catalogtypeid, catalogtypename,
    catalogbrandid, catalogbrandname, tags, price, oldprice, cost,
    stockquantity, trackinventory, published, deleted, createdonutc, updatedonutc,
    rowversion, variantconfiguration, isperishable, shelflifedays,
    expirywarningdays, expirycriticaldays, purchaseunit, purchasetaxrate,
    priceincludestax, defaultwarehouseid)
  VALUES (
    gen_random_uuid(), NULL, NULL, '${sku}', NULL, '${name}',
    'Release multi-shop synthetic product', 'Synthetic multi-shop test product.',
    1, '家庭清洁', 1, 'PilotBrand', ARRAY[]::text[], ${price}, NULL, 4.50,
    100, true, true, false, now(), now(), 0, NULL, false, NULL, 0, 0, '提', 0, true, 1)
  RETURNING id
)
INSERT INTO dbo.inventorybalance (
  productid, warehouseid, quantityonhand, quantityreserved, inventoryamount,
  averagecost, lastcost, reorderpoint, updatedonutc)
SELECT id, 1, 100, 0, 450, 4.50, 4.50, 0, now() FROM p;
UPDATE dbo.shopinstance SET writemode=0, inventoryenabled=true WHERE id=1;
COMMIT;
SQL

  docker exec -i eshop-release-staging-postgres-1 psql -U wk19 -d platformdb -v ON_ERROR_STOP=1 <<SQL
BEGIN;
INSERT INTO dbo.shop
  (id,name,state,ownerid,shopcategoryid,storageid,url,sslenabled,addressid,
   shopinstancekey,databasename,databaseprovisioningstatus,databaseprovisionedonutc,
   statusrevision,isdisabled,isopen,supportspickup)
VALUES
  (${i},'Release Shop ${i}',1,${owner_id},1,1,'release-shop-${i}',false,1,
   '${shop_key}','${db}',2,now(),1,false,true,true)
ON CONFLICT (id) DO UPDATE SET
  databasename=EXCLUDED.databasename,databaseprovisioningstatus=2,isdisabled=false,isopen=true;
INSERT INTO dbo.shopapplication
  (id,applicantsubject,name,contactname,phone,description,status,shopid,
   createdonutc,reviewedonutc,location,hostingmode,ownerglobalpersonid)
VALUES
  ('00000000-0000-0000-0000-00000000010${i}','${owner_guid}','Release Shop ${i}',
   '${owner_name}','Pilot multi-shop','Release multi-shop synthetic shop',2,${i},
   now(),now(),'','platform','${owner_guid}')
ON CONFLICT (id) DO NOTHING;
COMMIT;
SQL
done

echo "MULTISHOP_SEED_OK"
