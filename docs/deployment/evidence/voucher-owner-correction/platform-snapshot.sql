-- Platform database: platformdb; read-only acceptance snapshot.
BEGIN READ ONLY;
SELECT 'platform-correction-audit',count(*) FROM dbo.VoucherCorrectionAudit WHERE ShopId=1;
SELECT 'service-cases',count(*),'granted',count(*) FILTER(WHERE Payload->'Grant' IS NOT NULL AND Payload->'Grant'<>'null'::jsonb)
FROM dbo.FinancialServiceCase WHERE ShopId=1;
COMMIT;
