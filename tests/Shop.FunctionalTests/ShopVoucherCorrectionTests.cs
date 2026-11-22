using System.Net;
using Dapper;
using eShop.Shop.API;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Shop.FunctionalTests;

public sealed partial class ShopProcurementTests
{
    [TestMethod]
    public Task VoucherClassificationCorrectionRequiresIndependentReviewPreservesCashAndPostsOnce() => WithApiAsync(async(db,client,_)=>
    {
        var reviewer=Guid.NewGuid();
        await db.ExecuteAsync("INSERT INTO dbo.ShopStaff(GlobalPersonId,Role) VALUES(@reviewer,'Accountant')",new {reviewer});
        var account=await db.ExecuteScalarAsync<long>("SELECT Id FROM dbo.FundAccount WHERE Kind=0");
        var receipt=await ReadAsync<ShopFundTransaction>(client,HttpMethod.Post,Funds+"/receipts",new ShopFundPost(Guid.NewGuid(),account,100000,Remark:"投入本金"));
        var source=(await ReadAsync<ShopVoucherPage>(client,HttpMethod.Get,VoucherPath)).Items.Single();
        var before=await ReadAsync<ShopVoucherDetail>(client,HttpMethod.Get,$"{VoucherPath}/{source.VoucherKey}");
        Assert.AreEqual("1122",before.Lines.Single(l=>l.Credit>0).AccountCode);
        Assert.IsNotNull(before.Finding);
        StringAssert.Contains(before.Finding.Evidence,"投入本金");
        StringAssert.Contains(before.Finding.Evidence,"100,000.00");
        StringAssert.Contains(before.Finding.Explanation,"收回客户欠款");
        await db.ExecuteAsync("UPDATE dbo.ShopInstance SET InventoryEnabled=false,WriteMode=1");
        const string root="/api/shop/accounting/voucher-corrections";
        var proposal=new ShopVoucherCorrectionSubmit(Guid.NewGuid(),source.VoucherKey,DateOnly.FromDateTime(DateTime.UtcNow.AddHours(8)),
            "收款性质为投入本金，原应收科目不符","演示收款原单核查，原凭证及发生日期已核实",
            [new("1122",100000,0),new("3101",0,100000)]);
        await ErrorAsync(client,HttpMethod.Post,root,403,"forbidden",proposal,actor:Viewer);
        await ErrorAsync(client,HttpMethod.Post,root,404,"voucher_not_found",proposal with {OriginalVoucherKey=Guid.NewGuid()});
        await ErrorAsync(client,HttpMethod.Post,root,409,"voucher_correction_conflict",proposal with {Lines=[new("1001",100000,0),new("3101",0,100000)]});
        var submitted=await ReadAsync<ShopVoucherCorrection>(client,HttpMethod.Post,root,proposal);
        Assert.AreEqual("Submitted",submitted.State);
        var history=await ReadAsync<ShopVoucherCorrection[]>(client,HttpMethod.Get,$"{VoucherPath}/{source.VoucherKey}/corrections");
        Assert.AreEqual(submitted.CorrectionKey,history.Single().CorrectionKey);
        Assert.AreEqual(1L,(await ReadAsync<ShopVoucherCorrection>(client,HttpMethod.Post,root,proposal)).Version);
        await ErrorAsync(client,HttpMethod.Post,root,409,"voucher_correction_conflict",proposal with {Reason="changed"});
        await ErrorAsync(client,HttpMethod.Post,root,409,"voucher_correction_conflict",proposal with {CorrectionKey=Guid.NewGuid()});
        var path=$"{root}/{proposal.CorrectionKey}";
        await ErrorAsync(client,HttpMethod.Post,path+"/post",409,"voucher_correction_conflict",new ShopVoucherCorrectionPost(1));
        await ErrorAsync(client,HttpMethod.Post,path+"/review",403,"forbidden",new ShopVoucherCorrectionReview(1,true,"self"));
        await db.ExecuteAsync("UPDATE dbo.Account SET Name='现金科目（本店名称）' WHERE AccountCode='1001'");
        var approved=await ReadAsync<ShopVoucherCorrection>(client,HttpMethod.Post,path+"/review",new ShopVoucherCorrectionReview(1,true,"核对原单、日期、科目、资金不变，同意重分类"),actor:reviewer);
        Assert.AreEqual("Approved",approved.State);
        await ErrorAsync(client,HttpMethod.Post,path+"/post",403,"forbidden",new ShopVoucherCorrectionPost(approved.Version),actor:reviewer);
        await ErrorAsync(client,HttpMethod.Post,path+"/post",409,"voucher_correction_conflict",new ShopVoucherCorrectionPost(1));
        var posted=await ReadAsync<ShopVoucherCorrection>(client,HttpMethod.Post,path+"/post",new ShopVoucherCorrectionPost(approved.Version));
        Assert.AreEqual("Posted",posted.State);
        Assert.AreEqual(posted.ResultVoucherKey,(await ReadAsync<ShopVoucherCorrection>(client,HttpMethod.Post,path+"/post",new ShopVoucherCorrectionPost(approved.Version))).ResultVoucherKey);
        var after=await ReadAsync<ShopVoucherDetail>(client,HttpMethod.Get,$"{VoucherPath}/{source.VoucherKey}");
        Assert.AreEqual(before.Header,after.Header);
        CollectionAssert.AreEqual(before.Lines.Select(l=>l with {AccountName=null}).ToArray(),after.Lines.Select(l=>l with {AccountName=null}).ToArray());
        Assert.AreEqual("现金科目（本店名称）",after.Lines.Single(l=>l.AccountCode=="1001").AccountName);
        Assert.AreEqual(1,await db.ExecuteScalarAsync<int>("SELECT count(*) FROM dbo.FundTransaction"));
        Assert.AreEqual(100000m,await db.ExecuteScalarAsync<decimal>("SELECT sum(CASE Direction WHEN 1 THEN Amount ELSE -Amount END) FROM dbo.FundTransaction"));
        Assert.AreEqual(2,await db.ExecuteScalarAsync<int>("SELECT count(*) FROM dbo.Voucher"));
        Assert.AreEqual(0m,await db.ExecuteScalarAsync<decimal>("SELECT sum(e.Debit-e.Credit) FROM dbo.VoucherEntry e JOIN dbo.Account a ON a.Id=e.AccountId WHERE a.AccountCode='1122'"));
        Assert.AreEqual(100000m,await db.ExecuteScalarAsync<decimal>("SELECT sum(e.Credit-e.Debit) FROM dbo.VoucherEntry e JOIN dbo.Account a ON a.Id=e.AccountId WHERE a.AccountCode='3101'"));
        Assert.AreEqual(3,await db.ExecuteScalarAsync<int>("SELECT count(*) FROM dbo.DocumentAudit WHERE EntityType='VoucherCorrection'"));
        Assert.IsFalse(await db.ExecuteScalarAsync<bool>("SELECT InventoryEnabled FROM dbo.ShopInstance"));
        // Exercise the additional reversal guard after the normal inventory write gate is open (fixture only).
        await db.ExecuteAsync("UPDATE dbo.ShopInstance SET WriteMode=0,InventoryEnabled=true");
        await ErrorAsync(client,HttpMethod.Post,$"{VoucherPath}/{source.VoucherKey}/reverse",409,"voucher_correction_conflict",new ShopVoucherReversal("不得绕过更正流程"),key:"reverse-corrected-original");
        await ErrorAsync(client,HttpMethod.Post,$"{VoucherPath}/{posted.ResultVoucherKey}/reverse",409,"voucher_correction_conflict",new ShopVoucherReversal("不得拆开更正结果"),key:"reverse-correction-result");
        await ErrorAsync(client,HttpMethod.Post,$"{Funds}/transactions/{receipt.Id}/reverse",409,"voucher_correction_conflict",new ShopFundReverse(Guid.NewGuid()));
        Assert.AreEqual(1,await db.ExecuteScalarAsync<int>("SELECT count(*) FROM dbo.FundTransaction"));
    });

    [TestMethod]
    public Task VoucherCorrectionRejectsClosedPeriodReadonlyModeAndRollsBackFailedAudit() => WithApiAsync(async(db,client,_)=>
    {
        var reviewer=Guid.NewGuid();
        await db.ExecuteAsync("INSERT INTO dbo.ShopStaff(GlobalPersonId,Role) VALUES(@reviewer,'Accountant')",new {reviewer});
        var today=DateOnly.FromDateTime(DateTime.UtcNow.AddHours(8));
        var original=await ReadAsync<ShopVoucherDetail>(client,HttpMethod.Post,VoucherPath,new ShopVoucherDraft(Guid.NewGuid(),today,[new("1001",10,0),new("1122",0,10)]));
        await ReadAsync<ShopVoucherDetail>(client,HttpMethod.Post,$"{VoucherPath}/{original.Header.VoucherKey}/post",key:"original-post");
        const string root="/api/shop/accounting/voucher-corrections";
        var input=new ShopVoucherCorrectionSubmit(Guid.NewGuid(),original.Header.VoucherKey,today,"科目误分类","原单核查记录",[new("1122",10,0),new("3101",0,10)]);
        await ErrorAsync(client,HttpMethod.Post,root,409,"voucher_correction_conflict",input with {PostingDate=today.AddDays(1)});
        await ErrorAsync(client,HttpMethod.Post,root,409,"voucher_correction_conflict",input with {PostingDate=today.AddDays(-1)});
        await db.ExecuteAsync("UPDATE dbo.ShopInstance SET WriteMode=2");
        await ErrorAsync(client,HttpMethod.Post,root,423,"shop_write_paused",input);
        await db.ExecuteAsync("UPDATE dbo.ShopInstance SET WriteMode=1");
        await ReadAsync<ShopVoucherCorrection>(client,HttpMethod.Post,root,input);
        var path=$"{root}/{input.CorrectionKey}";
        var approved=await ReadAsync<ShopVoucherCorrection>(client,HttpMethod.Post,path+"/review",new ShopVoucherCorrectionReview(1,true,"同意"),actor:reviewer);
        await db.ExecuteAsync("""
            CREATE FUNCTION dbo.fail_correction_audit() RETURNS trigger LANGUAGE plpgsql AS $$
            BEGIN IF NEW.EntityType='VoucherCorrection' AND NEW.Action='Post' THEN RAISE EXCEPTION 'correction audit failed'; END IF; RETURN NEW; END; $$;
            CREATE TRIGGER test_correction_audit BEFORE INSERT ON dbo.DocumentAudit FOR EACH ROW EXECUTE FUNCTION dbo.fail_correction_audit();
            """);
        await Assert.ThrowsAsync<Npgsql.PostgresException>(()=>ReadAsync<ShopVoucherCorrection>(client,HttpMethod.Post,path+"/post",new ShopVoucherCorrectionPost(approved.Version)));
        Assert.AreEqual(1,await db.ExecuteScalarAsync<int>("SELECT count(*) FROM dbo.Voucher"));
        Assert.AreEqual("Approved",(await ReadAsync<ShopVoucherCorrection[]>(client,HttpMethod.Get,$"{VoucherPath}/{original.Header.VoucherKey}/corrections")).Single().State);
        await db.ExecuteAsync("DROP TRIGGER test_correction_audit ON dbo.DocumentAudit; DROP FUNCTION dbo.fail_correction_audit(); UPDATE dbo.AccountingPeriod SET Status=1,ClosedOnUtc=now(),ClosedBy=@Owner",new {Owner});
        await ErrorAsync(client,HttpMethod.Post,path+"/post",409,"period_closed",new ShopVoucherCorrectionPost(approved.Version));
    });
}
