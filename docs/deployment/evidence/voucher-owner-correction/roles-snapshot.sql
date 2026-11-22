-- Shop database: eshop_shop_0000000001; read-only acceptance snapshot.
BEGIN READ ONLY;
SELECT 'corrections',count(*) FROM dbo.DocumentAudit WHERE EntityType='VoucherCorrection';
SELECT 'staff',count(*) FROM dbo.ShopStaff WHERE IsActive AND Role='Accountant';
COMMIT;
