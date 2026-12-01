using System.Net;
using Dapper;
using eShop.Shop.API;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Npgsql;

namespace Shop.FunctionalTests;

public sealed partial class ShopProcurementTests
{
    private const string PhonePos="/api/shop/pos";

    [TestMethod]
    public Task PhoneCheckoutPostsOnceAndKeepsCustomerReceiptStockAndHistoryConsistent()=>WithApiAsync(async(db,client,_)=>
    {
        var (product,shift)=await SeedPhoneCompletionAsync(db);
        var person=Guid.NewGuid();var key=Guid.NewGuid();
        var preview=await PreparePhone(db,person,key,product,shift,10);
        var url=$"{PhonePos}/customer-checkouts/{key}/complete";
        await ErrorAsync(client,HttpMethod.Post,url,403,"forbidden",new PosCheckoutCompletion(true),actor:Viewer);
        await ErrorAsync(client,HttpMethod.Post,url,409,"pos_checkout_not_received",new PosCheckoutCompletion(true));
        await ShopPos.DecideCustomerCheckoutAsync(db,key,person,true,Ct);
        await ShopPos.ReportCustomerPaymentAsync(db,key,person,new("Other",10,"隔离模拟付款"),Ct);
        await ShopPos.ReviewCustomerReceiptAsync(db,key,Owner,true,"platform",new("NotFound","尚未查到"),Ct);
        await ErrorAsync(client,HttpMethod.Post,url,409,"pos_checkout_not_received",new PosCheckoutCompletion(true));
        await ShopPos.ReviewCustomerReceiptAsync(db,key,Owner,true,"platform",new("Received","隔离模拟核验，不扣真钱"),Ct);
        var disabled=await Assert.ThrowsAsync<ShopOperationException>(()=>ShopPos.CompleteCustomerCheckoutAsync(db,key,Owner,true,"platform",new(true),false,_=>Task.FromResult(true),Ct));
        Assert.AreEqual("pos_sandbox_disabled",disabled.Type);
        await Assert.ThrowsAsync<ShopOperationException>(()=>ShopPos.SellAsync(db,Owner,true,"platform","bypass",new(key,shift,[new(product,1)],new("Manual","Cash",10)),true,_=>Task.FromResult(true),Ct));
        var reviewed=await ReadAsync<PosShiftSummary>(client,HttpMethod.Get,$"{PhonePos}/shifts/{shift}/summary");
        await ErrorAsync(client,HttpMethod.Post,$"{PhonePos}/shifts/{shift}/close",409,"pos_checkout_pending",new PosCloseShift(0,0,null,0,reviewed.Revision),key:"phone-close-pending");
        var receipts=await Task.WhenAll(
            ReadAsync<PosReceipt>(client,HttpMethod.Post,url,new PosCheckoutCompletion(true)),
            ReadAsync<PosReceipt>(client,HttpMethod.Post,url,new PosCheckoutCompletion(true)));
        Assert.AreEqual(receipts[0].OrderId,receipts[1].OrderId);
        Assert.AreEqual(receipts[0].PaymentKey,receipts[1].PaymentKey);
        Assert.AreEqual("Sandbox",receipts[0].Provider);
        Assert.IsNotNull(receipts[0].ElectronicToken);
        Assert.AreEqual(1,await db.ExecuteScalarAsync<int>("SELECT count(*) FROM dbo.ShopOrder"));
        Assert.AreEqual(1,await db.ExecuteScalarAsync<int>("SELECT count(*) FROM dbo.PosPayment"));
        Assert.AreEqual(1,await db.ExecuteScalarAsync<int>("SELECT count(*) FROM dbo.FundTransaction"));
        Assert.IsTrue((await db.ExecuteScalarAsync<string>("SELECT Remark FROM dbo.FundTransaction"))!.Contains("模拟"));
        Assert.AreEqual(1,await db.ExecuteScalarAsync<int>("SELECT count(*) FROM dbo.SalesDelivery"));
        Assert.AreEqual(1,await db.ExecuteScalarAsync<int>("SELECT count(*) FROM dbo.PosElectronicReceipt"));
        Assert.AreEqual(1,await db.ExecuteScalarAsync<int>("SELECT count(*) FROM dbo.Voucher WHERE SourceType='SalesDelivery' AND TotalDebit=TotalCredit"));
        Assert.AreEqual(7m,await db.ExecuteScalarAsync<decimal>("SELECT sum(Revenue-Cost) FROM dbo.shop_gross_profit_events(@id)",new{id=receipts[0].OrderId}));
        Assert.AreEqual(1,await db.ExecuteScalarAsync<int>("SELECT count(*) FROM dbo.DocumentAudit WHERE EntityType='PosCustomerCheckout' AND Action='Completed'"));
        Assert.AreEqual(19m,await db.ExecuteScalarAsync<decimal>("SELECT QuantityOnHand FROM dbo.InventoryBalance WHERE ProductId=@product",new{product}));
        Assert.AreEqual(0,await db.ExecuteScalarAsync<int>("SELECT count(*) FROM dbo.MemberPointAccount"));
        Assert.IsTrue(await db.ExecuteScalarAsync<bool>("SELECT GlobalPersonId=@person AND PosCustomerEnabled FROM dbo.ShopOrder",new{person}));
        var history=await ShopPos.CustomerConsumptionAsync(db,person,0,20,Ct);
        Assert.AreEqual(1L,history.Total);Assert.AreEqual(10m,history.Orders.Single().Amount);
        Assert.AreEqual(1m,history.Orders.Single().Items.Single().Quantity);
        Assert.AreEqual(0L,(await ShopPos.CustomerConsumptionAsync(db,Guid.NewGuid(),0,20,Ct)).Total);
        Assert.AreEqual(receipts[0].OrderId,(await ReadAsync<PosCustomerCheckout>(client,HttpMethod.Get,$"{PhonePos}/customer-checkouts/{key}")).CompletedOrderId);
        Assert.AreEqual(receipts[0].OrderId,(await ShopPos.CompleteCustomerCheckoutAsync(db,key,Owner,true,"platform",new(true),false,_=>Task.FromResult(true),Ct)).OrderId);
        await ErrorAsync(client,HttpMethod.Post,url,409,"duplicate_request",new PosCheckoutCompletion(false));
    },sandboxEnabled:true);

    [TestMethod]
    public Task PhoneCheckoutRevalidatesPriceAndRollsBackPostingIfFinalAuditFails()=>WithApiAsync(async(db,client,_)=>
    {
        var (product,shift)=await SeedPhoneCompletionAsync(db);var person=Guid.NewGuid();var key=Guid.NewGuid();
        await PreparePhone(db,person,key,product,shift,10);
        await ShopPos.DecideCustomerCheckoutAsync(db,key,person,true,Ct);
        await ShopPos.ReportCustomerPaymentAsync(db,key,person,new("Other",10),Ct);
        await ShopPos.ReviewCustomerReceiptAsync(db,key,Owner,true,"platform",new("Received","模拟核验"),Ct);
        var url=$"{PhonePos}/customer-checkouts/{key}/complete";
        await db.ExecuteAsync("UPDATE dbo.Product SET Price=11 WHERE Id=@product",new{product});
        await ErrorAsync(client,HttpMethod.Post,url,409,"pos_checkout_changed",new PosCheckoutCompletion(true));
        await db.ExecuteAsync("UPDATE dbo.Product SET Price=10 WHERE Id=@product",new{product});
        await db.ExecuteAsync("""
            CREATE FUNCTION dbo.fail_phone_completion() RETURNS trigger LANGUAGE plpgsql AS $$
            BEGIN IF NEW.EntityType='PosCustomerCheckout' AND NEW.Action='Completed' THEN RAISE EXCEPTION 'isolated completion audit failure'; END IF; RETURN NEW; END; $$;
            CREATE TRIGGER test_phone_completion BEFORE INSERT ON dbo.DocumentAudit FOR EACH ROW EXECUTE FUNCTION dbo.fail_phone_completion();
            """);
        await Assert.ThrowsAsync<PostgresException>(()=>ReadAsync<PosReceipt>(client,HttpMethod.Post,url,new PosCheckoutCompletion(true)));
        Assert.AreEqual(0,await db.ExecuteScalarAsync<int>("SELECT count(*) FROM dbo.ShopOrder"));
        Assert.AreEqual(0,await db.ExecuteScalarAsync<int>("SELECT count(*) FROM dbo.FundTransaction"));
        Assert.AreEqual(0,await db.ExecuteScalarAsync<int>("SELECT count(*) FROM dbo.PosElectronicReceipt"));
        Assert.AreEqual(0,await db.ExecuteScalarAsync<int>("SELECT count(*) FROM dbo.Voucher"));
        Assert.AreEqual(20m,await db.ExecuteScalarAsync<decimal>("SELECT QuantityOnHand FROM dbo.InventoryBalance WHERE ProductId=@product",new{product}));
        Assert.AreEqual("CustomerReportedPaid",(await ReadAsync<PosCustomerCheckout>(client,HttpMethod.Get,$"{PhonePos}/customer-checkouts/{key}")).State);
        await db.ExecuteAsync("DROP TRIGGER test_phone_completion ON dbo.DocumentAudit; DROP FUNCTION dbo.fail_phone_completion()");
        Assert.AreEqual(10m,(await ReadAsync<PosReceipt>(client,HttpMethod.Post,url,new PosCheckoutCompletion(true))).Amount);
    },sandboxEnabled:true);

    [TestMethod]
    public Task PhoneCheckoutManualReceiptConsumesSavedCouponAndPointsExactlyOnce()=>WithApiAsync(async(db,client,_)=>
    {
        var (product,shift)=await SeedPhoneCompletionAsync(db);var person=Guid.NewGuid();var key=Guid.NewGuid();
        var member=await ShopPos.EnrollPosMemberAsync(db,person,Ct);
        await db.ExecuteAsync("""
            UPDATE dbo.MemberPointAccount SET Balance=200 WHERE PersonId=@person;
            INSERT INTO dbo.MemberPointLot(AccountId,GrantedOnUtc,ExpiresOnUtc,Remaining)
            SELECT Id,now(),now()+interval '365 days',200 FROM dbo.MemberPointAccount WHERE PersonId=@person;
            """,new{person});
        await ShopPos.IssueCouponAsync(db,Owner,"platform","phone-coupon",new("PHONE-COUPON",2,DateTimeOffset.UtcNow.AddDays(1)),Ct);
        var bank=await db.ExecuteScalarAsync<long>("INSERT INTO dbo.FundAccount(AccountKey,Name,Kind) VALUES(gen_random_uuid(),'Fixture bank',1) RETURNING Id");
        var png=Convert.FromBase64String("iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAQAAAC1HAwCAAAAC0lEQVR42mP8/x8AAwMCAO+jR1sAAAAASUVORK5CYII=");
        var qr=await ShopPosQr.SaveAsync(db,Owner,null,new(Guid.NewGuid(),"Fixture WeChat","WeChat","Fixture","1234",bank,png,"image/png",true),Ct);
        await ShopPos.PrepareCustomerCheckoutAsync(db,Owner,true,"platform",new(key,shift,member.MemberCode,[new(product,1)],7,"PHONE-COUPON",100),Ct);
        await ShopPos.DecideCustomerCheckoutAsync(db,key,person,true,Ct);
        await ShopPos.ReportCustomerPaymentAsync(db,key,person,new("WeChat",7,"fixture-ref"),Ct);
        await ShopPos.ReviewCustomerReceiptAsync(db,key,Owner,true,"platform",new("Received","已核对测试账户及参考号"),Ct);
        var input=new PosCheckoutCompletion(false,qr.Id,bank,"fixture-ref");
        var url=$"{PhonePos}/customer-checkouts/{key}/complete";
        var receipt=await ReadAsync<PosReceipt>(client,HttpMethod.Post,url,input);
        var replay=await ReadAsync<PosReceipt>(client,HttpMethod.Post,url,input);
        Assert.AreEqual(receipt.OrderId,replay.OrderId);
        Assert.AreEqual("Manual",receipt.Provider);Assert.AreEqual(7m,receipt.Amount);Assert.AreEqual(3m,receipt.Discount);
        Assert.AreEqual(100L,receipt.PointsRedeemed);Assert.AreEqual(107L,receipt.PointsBalance);
        Assert.AreEqual(1,await db.ExecuteScalarAsync<int>("SELECT count(*) FROM dbo.CouponRedemption"));
        Assert.AreEqual(1,await db.ExecuteScalarAsync<int>("SELECT count(*) FROM dbo.MemberPointTransaction"));
        Assert.AreEqual(1,await db.ExecuteScalarAsync<int>("SELECT count(*) FROM dbo.FundTransaction WHERE FundAccountId=@bank",new{bank}));
        Assert.AreEqual(1,await db.ExecuteScalarAsync<int>("SELECT count(*) FROM dbo.Voucher WHERE SourceType='SalesDelivery' AND TotalDebit=TotalCredit"));
    });

    private async Task<(long Product,long Shift)> SeedPhoneCompletionAsync(NpgsqlConnection db)
    {
        var warehouse=await db.ExecuteScalarAsync<long>("SELECT Id FROM dbo.Warehouse WHERE IsDefault");
        var product=await db.ExecuteScalarAsync<long>("INSERT INTO dbo.Product(Name,Price,TrackInventory) VALUES('Phone completion fixture',10,true) RETURNING Id");
        await db.ExecuteAsync("""
            INSERT INTO dbo.FundAccount(AccountKey,Name,Kind) SELECT gen_random_uuid(),'Fixture wallet',2 WHERE NOT EXISTS(SELECT 1 FROM dbo.FundAccount WHERE Kind=2 AND IsActive);
            INSERT INTO dbo.AccountingPeriod(Year,Month) VALUES(extract(year FROM now() AT TIME ZONE 'UTC')::int,extract(month FROM now() AT TIME ZONE 'UTC')::int) ON CONFLICT DO NOTHING;
            SELECT dbo.inventory_post(@product,@warehouse,20,3,'Initial',gen_random_uuid(),NULL,'phone-fixture',NULL,NULL);
            """,new{product,warehouse});
        var terminal=await ShopPos.RegisterAsync(db,Owner,"platform","phone-terminal",new(Guid.NewGuid(),"Phone completion",warehouse),Ct);
        var shift=await ShopPos.OpenAsync(db,Owner,"platform","phone-open",new(Guid.NewGuid(),terminal.Id,0),Ct);
        return(product,shift.Id);
    }
    private Task<PosCustomerCheckout> PreparePhone(NpgsqlConnection db,Guid person,Guid key,long product,long shift,decimal amount)=>
        ShopPos.PrepareCustomerCheckoutAsync(db,Owner,true,"platform",new(key,shift,"P-"+Guid.NewGuid().ToString("N").ToUpperInvariant(),[new(product,1)],amount),Ct,(_,_)=>Task.FromResult<Guid?>(person));
}
