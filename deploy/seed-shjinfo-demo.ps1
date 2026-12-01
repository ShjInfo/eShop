[CmdletBinding()]
param(
    [string]$Container = 'postgres-81660f69',
    [string]$StorageRoot = '',
    [switch]$RestoreImagesOnly
)
$ErrorActionPreference = 'Stop'
$repo = Split-Path -Parent $PSScriptRoot
if ([string]::IsNullOrWhiteSpace($StorageRoot)) { $StorageRoot = Join-Path $repo 'src\PlatformAdmin.API\App_Data\hosted-shop-storage\1' }
$evidence = Join-Path $repo 'artifacts\shjinfo-demo'
[IO.Directory]::CreateDirectory($evidence) | Out-Null
$containerInfo = docker inspect $Container | ConvertFrom-Json
if ($LASTEXITCODE -ne 0) { throw '本机 PostgreSQL 容器不可用。' }
$passwordEntry = $containerInfo[0].Config.Env | Where-Object { $_.StartsWith('POSTGRES_PASSWORD=') }
if (!$passwordEntry) { throw '本机 PostgreSQL 容器未配置口令。' }
$dbPassword = $passwordEntry.Substring(18)
function Invoke-DemoSql([string]$Database, [string]$Sql) {
    $result = $Sql | docker exec -i -e "PGPASSWORD=$dbPassword" $Container psql -X -qAt -v ON_ERROR_STOP=1 -U postgres -d $Database
    if ($LASTEXITCODE -ne 0) { throw "演示数据 SQL 执行失败：$Database" }
    return $result -join "`n"
}
$shop = Invoke-DemoSql 'platformdb' @'
SELECT json_build_object('id',s.id,'name',s.name,'database',s.databasename,'owner',p.username)
FROM dbo.shop s JOIN dbo.person p ON p.id=s.ownerid
WHERE s.id=1 AND lower(p.username)='shjinfo' AND NOT s.isdisabled AND s.databaseprovisioningstatus=2;
'@ | ConvertFrom-Json
if (!$shop -or $shop.database -ne 'eshop_shop_0000000001') { throw '目标店铺与预期不符，未写入。' }
$identity = Invoke-DemoSql $shop.database "SELECT ownerusername FROM dbo.shopinstance WHERE id=1 AND globalshopid=1 AND isactive;"
if ($identity -ne 'shjinfo') { throw '店铺实例身份与预期不符，未写入。' }
# Recover only files matching the existing demo metadata, without reseeding business data.
if ($RestoreImagesOnly) {
    $root = [IO.Path]::GetFullPath($StorageRoot).TrimEnd('\')+'\'
    $workspace = [IO.Path]::GetFullPath($repo).TrimEnd('\')+'\'
    if (!$root.StartsWith($workspace,[StringComparison]::OrdinalIgnoreCase)) { throw '图片目录必须位于本仓库。' }
    $assets = Invoke-DemoSql $shop.database @'
SELECT coalesce(json_agg(x),'[]') FROM (
 SELECT p.id,a.bucketname,a.objectkey,a.length,a.contenthash FROM dbo.Product p
 JOIN dbo.ImageAsset a ON a.OwnerType='Product' AND a.OwnerKey=p.ProductKey
 WHERE p.SKU LIKE 'DEMO-SHJINFO-%' AND NOT p.Deleted
) x;
'@ | ConvertFrom-Json
    $recovered=@()
    foreach($asset in $assets) {
        if($asset.bucketname -ne 'shop-media' -or $asset.objectkey -notmatch '^products/demo-shjinfo-v1/[0-9]{3}-(fake_product_0[1-4]\.png)$') { throw '图片对象不属于已知演示资产，未恢复。' }
        $source=Join-Path $repo ('src\ClientApp\Resources\Images\'+$Matches[1])
        if((Get-Item -LiteralPath $source).Length -ne $asset.length -or (Get-FileHash -LiteralPath $source -Algorithm SHA256).Hash -ne $asset.contenthash) { throw '原图与数据库校验值不一致，未恢复。' }
        $target=[IO.Path]::GetFullPath((Join-Path $root ('shop-media/'+$asset.objectkey)))
        if(!$target.StartsWith($root,[StringComparison]::OrdinalIgnoreCase)) { throw '图片路径越界，未恢复。' }
        if(Test-Path -LiteralPath $target) {
            if((Get-FileHash -LiteralPath $target -Algorithm SHA256).Hash -ne $asset.contenthash) { throw '目标存在不同内容，未覆盖。' }
        } else {
            [IO.Directory]::CreateDirectory([IO.Path]::GetDirectoryName($target)) | Out-Null
            Copy-Item -LiteralPath $source -Destination $target
        }
        $recovered += [pscustomobject]@{ProductId=$asset.id;ObjectKey=$asset.objectkey;Hash=(Get-FileHash -LiteralPath $target -Algorithm SHA256).Hash}
    }
    $recovered | ConvertTo-Json | Set-Content (Join-Path $evidence 'images-restored.json') -Encoding utf8
    Write-Host ('已核验并恢复 {0} 份演示商品图片；未修改数据库。' -f $recovered.Count)
    return
}
$shop | ConvertTo-Json | Set-Content (Join-Path $evidence 'target.json') -Encoding utf8
Invoke-DemoSql $shop.database @'
SELECT json_build_object('products',(SELECT coalesce(json_agg(p),'[]') FROM (SELECT id,name,sku,price,stockquantity,published FROM dbo.product ORDER BY id) p),
    'storefront',(SELECT row_to_json(s) FROM dbo.shopstorefront s WHERE id=1));
'@ | Set-Content (Join-Path $evidence ('before-'+(Get-Date -Format 'yyyyMMdd-HHmmss')+'.json')) -Encoding utf8

$root = [IO.Path]::GetFullPath($StorageRoot)
$workspace = [IO.Path]::GetFullPath($repo).TrimEnd('\')+'\'
if (!$root.StartsWith($workspace,[StringComparison]::OrdinalIgnoreCase)) { throw '图片目录必须位于本仓库。' }
$imageDirectory = Join-Path $root 'shop-media\products\demo-shjinfo-v1'
[IO.Directory]::CreateDirectory($imageDirectory) | Out-Null
$imageRows = @()
foreach ($number in 1..4) {
    $name = 'fake_product_{0:00}.png' -f $number
    $source = Join-Path $repo "src\ClientApp\Resources\Images\$name"
    $target = Join-Path $imageDirectory $name
    if (!(Test-Path -LiteralPath $source -PathType Leaf)) { throw "缺少演示图片：$name" }
    Copy-Item -LiteralPath $source -Destination $target
    $length = (Get-Item -LiteralPath $target).Length
    $hash = (Get-FileHash -LiteralPath $target -Algorithm SHA256).Hash.ToLowerInvariant()
    $codes = switch ($number) { 1 { '001','005','011' } 2 { '002','006','009','012' } 3 { '003','007','010' } 4 { '004','008' } }
    foreach ($code in $codes) { Copy-Item -LiteralPath $source -Destination (Join-Path $imageDirectory "$code-$name") }
    $imageRows += "($number,'products/demo-shjinfo-v1/$name',$length,'$hash')"
}
$sql = @'
BEGIN;
SELECT pg_advisory_xact_lock(751029,121121);
CREATE TEMP TABLE demo_seed(code text,name text,price numeric,stock int,published boolean,kind text,image int) ON COMMIT DROP;
INSERT INTO demo_seed VALUES
('001','[演示]01 运动手表·日常购买',199.99,100,true,'normal',1),
('002','[演示]02 骑行头盔·选型调价',129.90,100,true,'variant',2),
('003','[演示]03 户外背包·满减',200,100,true,'quantity',3),
('004','[演示]04 保暖外套·限折',399,100,true,'percentage',4),
('005','[演示]05 运动手表·直降',299,100,true,'reduction',1),
('006','[演示]06 体验头盔·免单',99,30,true,'free',2),
('007','[演示]07 轻量背包·活动预告',159,100,true,'upcoming',3),
('008','[演示]08 户外外套·全优惠体验',299,100,true,'all',4),
('009','[演示]09 骑行头盔·缺货',79.90,0,true,'normal',2),
('010','[演示]10 户外背包·已下架',89.90,30,false,'normal',3),
('011','[演示]11 运动手表·满意后付款',189,100,true,'satisfied',1),
('012','[演示]12 基础头盔·组合搭配',99,100,true,'normal',2);
INSERT INTO dbo.CatalogMetadata(Kind,Name) VALUES('categories','演示商品'),('brands','街商汇演示') ON CONFLICT DO NOTHING;
INSERT INTO dbo.Product(Sku,Name,ShortDescription,FullDescription,Price,OldPrice,Cost,StockQuantity,TrackInventory,Published,
    CatalogTypeId,CatalogTypeName,CatalogBrandId,CatalogBrandName,Tags,VariantConfiguration)
SELECT 'DEMO-SHJINFO-'||d.code,d.name,
    '仅供本机模拟体验，不作真实交易。',
    '【演示数据】本商品由 shjinfo 演示店准备，可练习浏览、选型、优惠和购物车操作；价格、库存与活动均为测试数据。尝与奖仅展示约定规则，不自动提供试用、延期付款、抽奖或发奖。',
    d.price,d.price+50,round(d.price*0.4,2),d.stock,true,d.published,
    (SELECT id FROM dbo.CatalogMetadata WHERE kind='categories' AND name='演示商品'),'演示商品',
    (SELECT id FROM dbo.CatalogMetadata WHERE kind='brands' AND name='街商汇演示'),'街商汇演示',ARRAY['演示','仅供模拟'],
    jsonb_build_object('Values',CASE WHEN d.kind='variant' THEN jsonb_build_array(
        jsonb_build_object('Id','70211121-0000-4000-8000-000000000001','Attribute','型号','Value','标准款','PriceAdjustment',0,'Required',true),
        jsonb_build_object('Id','70211121-0000-4000-8000-000000000002','Attribute','型号','Value','升级款','PriceAdjustment',50,'Required',true),
        jsonb_build_object('Id','70211121-0000-4000-8000-000000000003','Attribute','颜色','Value','黑色','PriceAdjustment',0),
        jsonb_build_object('Id','70211121-0000-4000-8000-000000000004','Attribute','颜色','Value','银色','PriceAdjustment',10)) ELSE '[]'::jsonb END,
        'Combinations','[]'::jsonb,'AllowsCoupons',true,'AllowsComments',true,'AllowsRatings',true,
        'QuantityPrices',CASE WHEN d.kind IN ('quantity','all') THEN jsonb_build_array(
            jsonb_build_object('MinimumQuantity',3,'UnitPrice',d.price-30),jsonb_build_object('MinimumQuantity',5,'UnitPrice',d.price-50)) ELSE '[]'::jsonb END,
        'Offer',CASE WHEN d.kind IN ('percentage','reduction','free','upcoming','all') THEN jsonb_build_object(
            'IsPercentage',d.kind<>'reduction','Discount',CASE WHEN d.kind='free' THEN 100 WHEN d.kind='reduction' THEN 50 ELSE 20 END,
            'StartsAt',CASE WHEN d.kind='upcoming' THEN now()+interval '1 day' ELSE now()-interval '1 hour' END,'EndsAt',now()+interval '30 days') ELSE NULL END,
        'TrialMode',CASE WHEN d.kind='all' THEN 'TryBeforeBuying' WHEN d.kind='satisfied' THEN 'PayWhenSatisfied' ELSE 'None' END,
        'TrialTerms',CASE WHEN d.kind='all' THEN '【演示规则】到店体验1天，体验后决定是否购买；本机演示不实际履约。' WHEN d.kind='satisfied' THEN '【演示规则】体验3天，满意后按约定付款；本机演示不提供实际延期付款。' ELSE NULL END,
        'HasPurchaseLottery',d.kind='all','LotteryTerms',CASE WHEN d.kind='all' THEN '【演示规则】每单1次机会，示例奖品为20元店铺券；本机演示不抽奖、不发奖。' ELSE NULL END)
FROM demo_seed d WHERE NOT EXISTS(SELECT 1 FROM dbo.Product p WHERE p.Sku='DEMO-SHJINFO-'||d.code);

CREATE TEMP TABLE demo_images(number int,objectkey text,length bigint,hash text) ON COMMIT DROP;
INSERT INTO demo_images VALUES __IMAGE_ROWS__;
INSERT INTO dbo.ImageAsset(ImageKey,OwnerType,OwnerKey,StorageProvider,BucketName,ObjectKey,MimeType,Length,Variant,IsPrimary,AltText,ContentHash)
SELECT gen_random_uuid(),'Product',p.ProductKey,'FileSystem','shop-media',replace(i.objectkey,'fake_product_',d.code||'-fake_product_'),'image/png',i.length,'catalog',true,'演示商品图片',i.hash
FROM demo_seed d JOIN dbo.Product p ON p.Sku='DEMO-SHJINFO-'||d.code JOIN demo_images i ON i.number=d.image
WHERE NOT EXISTS(SELECT 1 FROM dbo.ImageAsset a WHERE a.OwnerType='Product' AND a.OwnerKey=p.ProductKey);

INSERT INTO dbo.ShopBundle(Name,TotalPrice) SELECT '[演示] 骑行入门组合（手表1＋头盔1）',269.90
WHERE NOT EXISTS(SELECT 1 FROM dbo.ShopBundle WHERE Name='[演示] 骑行入门组合（手表1＋头盔1）');
INSERT INTO dbo.ShopBundle(Name,TotalPrice) SELECT '[演示] 户外体验组合（背包1＋外套1）',399
WHERE NOT EXISTS(SELECT 1 FROM dbo.ShopBundle WHERE Name='[演示] 户外体验组合（背包1＋外套1）');
INSERT INTO dbo.ShopBundleLine(BundleId,ProductId,Quantity)
SELECT b.id,p.id,1 FROM dbo.ShopBundle b JOIN (VALUES
    ('[演示] 骑行入门组合（手表1＋头盔1）','001'),('[演示] 骑行入门组合（手表1＋头盔1）','012'),
    ('[演示] 户外体验组合（背包1＋外套1）','003'),('[演示] 户外体验组合（背包1＋外套1）','008')) x(name,code) ON x.name=b.name
JOIN dbo.Product p ON p.Sku='DEMO-SHJINFO-'||x.code ON CONFLICT DO NOTHING;

INSERT INTO dbo.ShopCoupon(Code,Name,IsPercentage,Discount,Enabled) VALUES
('DEMO-SHJINFO-10','[演示] 满100减10',false,10,true),('DEMO-SHJINFO-90','[演示] 商品9折券',true,10,true) ON CONFLICT(Code) DO NOTHING;
INSERT INTO dbo.ShopCouponClaimRule(CouponId,AllowedShopId,ProductIds,MinimumAmount,MinimumUnits,ClaimLimit,StartsOnUtc,ExpiresOnUtc)
SELECT c.id,1,ARRAY(SELECT id FROM dbo.Product WHERE Sku LIKE 'DEMO-SHJINFO-%'),CASE WHEN c.code='DEMO-SHJINFO-10' THEN 100 ELSE 0 END,1,5,now()-interval '1 hour',now()+interval '30 days'
FROM dbo.ShopCoupon c WHERE c.code IN ('DEMO-SHJINFO-10','DEMO-SHJINFO-90') ON CONFLICT(CouponId) DO NOTHING;

INSERT INTO dbo.HostedProductReview(ProductId,PersonId,Comment,Rating)
SELECT p.id,x.person::uuid,x.comment,x.rating FROM dbo.Product p CROSS JOIN (VALUES
('70211121-1111-4111-8111-000000000001','【演示评价】外观与介绍一致，供星级展示测试。',5),
('70211121-1111-4111-8111-000000000002','【演示评价】体验良好，供评价与回复测试。',4),
('70211121-1111-4111-8111-000000000003','【演示评价】模拟顾客评价，不是真实消费反馈。',5)) x(person,comment,rating)
WHERE p.Sku='DEMO-SHJINFO-008' ON CONFLICT(ProductId,PersonId) DO NOTHING;

INSERT INTO dbo.ShopStorefront AS storefront(Id,Revision,Announcement,ThemeColor,FeaturedProductIds)
VALUES(1,gen_random_uuid(),'【本机演示店】商品、优惠与库存仅供模拟体验，请勿用于真实交易。','#155E63',
    ARRAY(SELECT id::int FROM dbo.Product WHERE Sku IN ('DEMO-SHJINFO-001','DEMO-SHJINFO-002','DEMO-SHJINFO-004','DEMO-SHJINFO-006','DEMO-SHJINFO-007','DEMO-SHJINFO-008') ORDER BY Sku))
ON CONFLICT(Id) DO UPDATE SET Revision=gen_random_uuid(),
    Announcement=CASE WHEN nullif(trim(storefront.Announcement),'') IS NULL THEN excluded.Announcement ELSE storefront.Announcement END,
    FeaturedProductIds=CASE WHEN cardinality(storefront.FeaturedProductIds)=0 THEN excluded.FeaturedProductIds ELSE storefront.FeaturedProductIds END;
COMMIT;
SELECT json_build_object('products',(SELECT json_agg(p) FROM (SELECT id,sku,name,price,stockquantity,published FROM dbo.Product WHERE Sku LIKE 'DEMO-SHJINFO-%' ORDER BY Sku) p),
    'bundles',(SELECT json_agg(b) FROM (SELECT id,name,totalprice FROM dbo.ShopBundle WHERE Name LIKE '[演示]%') b),
    'coupons',(SELECT json_agg(c) FROM (SELECT id,code,name FROM dbo.ShopCoupon WHERE Code LIKE 'DEMO-SHJINFO-%') c),
    'featured',(SELECT FeaturedProductIds FROM dbo.ShopStorefront WHERE id=1));
'@
$sql = $sql.Replace('__IMAGE_ROWS__', ($imageRows -join ','))
$result = Invoke-DemoSql $shop.database $sql
# Advisory lock returns an empty row; row JSON aggregates may contain embedded newlines.
$json = $result.Trim()
$json | Set-Content (Join-Path $evidence 'seeded.json') -Encoding utf8
$summary = $json | ConvertFrom-Json
[pscustomobject]@{ Shop=$shop.name; Owner=$shop.owner; Products=$summary.products.Count; Bundles=$summary.bundles.Count; Coupons=$summary.coupons.Count; Evidence=$evidence }
$dbPassword = $null
