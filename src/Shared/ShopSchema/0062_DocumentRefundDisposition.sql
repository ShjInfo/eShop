ALTER TABLE dbo.DocumentServiceLineState DROP CONSTRAINT documentservicelinestate_finaldisposition_check;
ALTER TABLE dbo.DocumentServiceLineState ADD CONSTRAINT CK_DocumentServiceLineState_FinalDisposition
    CHECK (FinalDisposition IN ('Retained','RefundPending','Refunded'));
UPDATE dbo.DocumentServiceLineState line SET FinalDisposition='RefundPending'
FROM dbo.DocumentServiceOrder o WHERE line.OrderId=o.OrderId AND o.State='RefundPending' AND line.FinalDisposition='Refunded';
