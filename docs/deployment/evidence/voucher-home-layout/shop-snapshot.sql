BEGIN READ ONLY;
SELECT 'shop',row_to_json(s) FROM (SELECT id,WriteMode,InventoryEnabled,RowVersion FROM dbo.ShopInstance) s;
SELECT 'fund',count(*),md5(COALESCE(string_agg(row_to_json(t)::text,'' ORDER BY id),'')) FROM dbo.FundTransaction t;
SELECT 'voucher',count(*),md5(COALESCE(string_agg(row_to_json(t)::text,'' ORDER BY id),'')) FROM dbo.Voucher t;
SELECT 'audit',Action,count(*) FROM dbo.DocumentAudit GROUP BY Action ORDER BY Action;
SELECT 'draft',AfterJson->>'Revision' FROM dbo.DocumentAudit WHERE EntityType='InventoryOpeningDraft' AND Action='Save' ORDER BY Id DESC LIMIT 1;
COMMIT;
