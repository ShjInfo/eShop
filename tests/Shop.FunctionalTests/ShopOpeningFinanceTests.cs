using Dapper;
using eShop.Shop.API;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Shop.FunctionalTests;

public sealed partial class ShopOpeningStockTests
{
    [TestMethod]
    public Task AuxiliaryAndPhotoDraftRoundTripsWithoutPostingAndRejectsForgedInput() => WithShopAsync(async db=>
    {
        var draft=await ShopOpeningStockService.GetDraftAsync(db,Ct);
        using var bitmap=new SkiaSharp.SKBitmap(2,2);
        bitmap.Erase(SkiaSharp.SKColors.White);
        using var image=SkiaSharp.SKImage.FromBitmap(bitmap);
        using var png=image.Encode(SkiaSharp.SKEncodedImageFormat.Png,100);
        var photo=new ShopOpeningDocumentPhoto(Guid.NewGuid(),"receipt.png","image/png",png.ToArray());
        var line=new ShopOpeningMoneyLine(Guid.NewGuid(),"Receivable","历史客户甲","OLD-001",10,AuxiliaryCode:"WL-YS-01",Photos:[photo]);
        var saved=await ShopOpeningStockService.SaveDraftAsync(db,draft with {Finance=draft.Finance! with {Balances=[line]}},Owner,Ct);
        var reloaded=await ShopOpeningStockService.GetDraftAsync(db,Ct);
        Assert.AreEqual("WL-YS-01",reloaded.Finance!.Balances.Single().AuxiliaryCode);
        CollectionAssert.AreEqual(photo.Data,reloaded.Finance.Balances.Single().Photos!.Single().Data);
        Assert.Contains("历史客户甲",await ShopOpeningStockService.OpeningPartiesAsync(db,Ct));
        Assert.IsFalse(await EnabledAsync(db));
        Assert.AreEqual(0,await CountAsync(db,"SELECT count(*) FROM dbo.OpeningBalance"));
        Task Save(ShopOpeningMoneyLine invalid)=>ShopOpeningStockService.SaveDraftAsync(db,saved with {Finance=saved.Finance! with {Balances=[invalid]}},Owner,Ct);
        await Assert.ThrowsAsync<ShopOperationException>(()=>Save(line with {AuxiliaryCode="QT-YJ-01"}));
        await Assert.ThrowsAsync<ShopOperationException>(()=>Save(line with {AuxiliaryCode="forged"}));
        await Assert.ThrowsAsync<ShopOperationException>(()=>Save(line with {Photos=[photo with {ContentType="image/jpeg"}]}));
        await Assert.ThrowsAsync<ShopOperationException>(()=>Save(line with {Photos=[photo with {Data=[1,2,3]}]}));
        await Assert.ThrowsAsync<ShopOperationException>(()=>Save(line with {Photos=[photo with {Data=new byte[ShopOpeningAuxiliaries.MaxPhotoBytes+1]}]}));
        await Assert.ThrowsAsync<ShopOperationException>(()=>Save(line with {Photos=[photo with {FileName="../receipt.png"}]}));
        Assert.AreEqual(saved.Revision,(await ShopOpeningStockService.GetDraftAsync(db,Ct)).Revision);
    });

    private static ShopOpeningDraft ReadyFinance(ShopOpeningDraft draft)
    {
        var f=draft.Finance!;
        return draft with {OpeningDate=new(draft.OpeningDate.Year,draft.OpeningDate.Month,1),Finance=f with {
            Funds=f.Funds.Select(l=>l with {Amount=0,Confirmed=true}).ToArray(),FundsConfirmed=true,NoFunds=true,
            OrdersConfirmed=true,BalancesConfirmed=true,NoBalances=true,OtherConfirmed=true,NoOther=true,
            Equity=draft.Lines.Sum(l=>(l.Quantity??0)*(l.UnitCost??0)),EquityConfirmed=true}};
    }

    [TestMethod]
    public Task FinancialOpeningPersistsPreviewsAndCommitsStockFundsAndBalancedJournalExactlyOnce() => WithShopAsync(async db=>
    {
        await ProductAsync(db,10,4);
        await db.ExecuteAsync("UPDATE dbo.ShopInstance SET WriteMode=0");
        var draft=await ShopOpeningStockService.GetDraftAsync(db,Ct);
        var incomplete=await ShopOpeningStockService.SaveDraftAsync(db,draft,Owner,Ct);
        await Assert.ThrowsAsync<ShopOperationException>(()=>ShopOpeningStockService.PreviewDraftAsync(db,new(true,"MAIN",incomplete.Revision),Ct));
        draft=ReadyFinance(incomplete with {Lines=incomplete.Lines.Select(l=>l with {Quantity=8,UnitCost=3,Confirmed=true}).ToArray()});
        var f=draft.Finance!;
        ShopOpeningMoneyLine Line(string kind,decimal amount)=>new(Guid.NewGuid(),kind,"本机验收往来方",kind,amount,DateOnly.FromDateTime(DateTime.Today),"仅测试",true);
        draft=draft with {Finance=f with {Funds=f.Funds.Select((l,i)=>l with {Amount=i==0?100:0}).ToArray(),NoFunds=false,
            Balances=[Line("Receivable",30),Line("Payable",20),Line("AdvancePaid",10),Line("AdvanceReceived",5)],NoBalances=false,
            OtherItems=[Line("DepositPaid",4),Line("DepositReceived",3),Line("AccruedExpense",6),Line("PrepaidExpense",8),Line("SettledExpense",9)],NoOther=false,
            Equity=142}};
        var saved=await ShopOpeningStockService.SaveDraftAsync(db,draft,Owner,Ct);
        var reloaded=await ShopOpeningStockService.GetDraftAsync(db,Ct);
        Assert.HasCount(4,reloaded.Finance!.Balances);Assert.HasCount(5,reloaded.Finance.OtherItems);
        var preview=await ShopOpeningStockService.PreviewDraftAsync(db,new(true,"MAIN",saved.Revision),Ct);
        Assert.AreEqual(142m,preview.Finance!.ExpectedEquity);Assert.AreEqual(0m,preview.Finance.Difference);
        Assert.AreEqual(9m,preview.Finance.HistoricalExpenses);
        Assert.AreEqual(0,await CountAsync(db,"SELECT count(*) FROM dbo.FundTransaction"));
        Assert.AreEqual(0,await CountAsync(db,"SELECT count(*) FROM dbo.OpeningBalance"));
        Assert.IsFalse(await EnabledAsync(db));
        await db.ExecuteAsync("UPDATE dbo.ShopInstance SET WriteMode=1");
        await ShopOpeningStockService.ExecuteAsync(db,new(false,"MAIN",saved.Revision),Owner,Ct);
        Assert.IsTrue(await EnabledAsync(db));
        Assert.AreEqual(100m,await db.ExecuteScalarAsync<decimal>("SELECT sum(CASE Direction WHEN 1 THEN Amount ELSE -Amount END) FROM dbo.FundTransaction"));
        Assert.AreEqual(0m,await db.ExecuteScalarAsync<decimal>("SELECT sum(Debit-Credit) FROM dbo.OpeningBalance"));
        Assert.AreEqual(142m,await db.ExecuteScalarAsync<decimal>("SELECT b.Credit FROM dbo.OpeningBalance b JOIN dbo.Account a ON a.Id=b.AccountId WHERE a.AccountCode='3999'"));
        Assert.AreEqual(0,await CountAsync(db,"SELECT count(*) FROM dbo.OpeningBalance b JOIN dbo.Account a ON a.Id=b.AccountId WHERE a.Category IN (4,5)"));
        Assert.AreEqual(0,await CountAsync(db,"SELECT count(*) FROM dbo.ShopOrder"));
        var record=await ShopOpeningStockService.FinancialRecordAsync(db,Ct);
        Assert.AreEqual(142m,record.Summary!.Equity);Assert.AreEqual(9,record.Detail!.Balances.Count+record.Detail.OtherItems.Count);
        await ShopOpeningStockService.ExecuteAsync(db,new(false,"MAIN",saved.Revision),Owner,Ct);
        Assert.AreEqual(1,await CountAsync(db,"SELECT count(*) FROM dbo.FundTransaction"));
        Assert.AreEqual(1,await CountAsync(db,"SELECT count(*) FROM dbo.DocumentAudit WHERE EntityType='ShopFinancialOpening' AND Action='Apply'"));
    });

    [TestMethod]
    public Task FinancialOpeningRejectsUnbalancedDuplicateForgedAndChangedDataAndRollsBackAtomically() => WithShopAsync(async db=>
    {
        await ProductAsync(db,2,4);
        var draft=await ShopOpeningStockService.GetDraftAsync(db,Ct);
        draft=ReadyFinance(draft with {Lines=draft.Lines.Select(l=>l with {Quantity=2,UnitCost=4,Confirmed=true}).ToArray()});
        var saved=await ShopOpeningStockService.SaveDraftAsync(db,draft with {Finance=draft.Finance! with {Equity=7}},Owner,Ct);
        Assert.AreEqual("opening_unbalanced",(await Assert.ThrowsAsync<ShopOperationException>(()=>ShopOpeningStockService.PreviewDraftAsync(db,new(true,"MAIN",saved.Revision),Ct))).Type);
        var line=new ShopOpeningMoneyLine(Guid.NewGuid(),"Receivable","客户","same",2,Confirmed:true);
        await Assert.ThrowsAsync<ShopOperationException>(()=>ShopOpeningStockService.SaveDraftAsync(db,saved with {Finance=saved.Finance! with {Balances=[line,line with {LineKey=Guid.NewGuid()}]}},Owner,Ct));
        saved=await ShopOpeningStockService.SaveDraftAsync(db,ReadyFinance(saved) with {Finance=ReadyFinance(saved).Finance! with {
            ExistingItems=[new("Receivable","forged","fake",999)]}},Owner,Ct);
        Assert.IsEmpty(saved.Finance!.ExistingItems);
        var preview=await ShopOpeningStockService.PreviewDraftAsync(db,new(true,"MAIN",saved.Revision),Ct);
        Assert.AreEqual(8m,preview.Finance!.ExpectedEquity);
        var period=await db.ExecuteScalarAsync<long>("INSERT INTO dbo.AccountingPeriod(Year,Month) VALUES(@year,@month) RETURNING Id",new {year=saved.OpeningDate.Year,month=saved.OpeningDate.Month});
        await db.ExecuteAsync("INSERT INTO dbo.OpeningBalance(AccountId,PeriodId,Debit,Credit) SELECT Id,@period,1,0 FROM dbo.Account WHERE AccountCode='1001'",new {period});
        Assert.AreEqual("opening_existing_finance",(await Assert.ThrowsAsync<ShopOperationException>(()=>ShopOpeningStockService.PreviewDraftAsync(db,new(true,"MAIN",saved.Revision),Ct))).Type);
        await db.ExecuteAsync("DELETE FROM dbo.OpeningBalance WHERE PeriodId=@period; DELETE FROM dbo.AccountingPeriod WHERE Id=@period",new {period});
        await db.ExecuteAsync("UPDATE dbo.FundAccount SET Name=Name||' changed' WHERE Id=(SELECT min(Id) FROM dbo.FundAccount)");
        Assert.AreEqual("opening_finance_changed",(await Assert.ThrowsAsync<ShopOperationException>(()=>ShopOpeningStockService.ExecuteAsync(db,new(false,"MAIN",saved.Revision),Owner,Ct))).Type);
        Assert.IsFalse(await EnabledAsync(db));
        var reloaded=await ShopOpeningStockService.GetDraftAsync(db,Ct);
        Assert.IsFalse(reloaded.Finance!.FundsConfirmed);
        var ready=ReadyFinance(reloaded);
        saved=await ShopOpeningStockService.SaveDraftAsync(db,ready with {Finance=ready.Finance! with {
            Funds=ready.Finance.Funds.Select((l,i)=>l with {Amount=i==0?50:0}).ToArray(),NoFunds=false,Equity=58}},Owner,Ct);
        // A failure after stock posting must roll back stock, fund, account and enablement together.
        await db.ExecuteAsync("""
            CREATE FUNCTION dbo.fail_financial_opening() RETURNS trigger LANGUAGE plpgsql AS $$
            BEGIN IF NEW.EntityType='ShopFinancialOpening' THEN RAISE EXCEPTION 'financial audit failed'; END IF; RETURN NEW; END; $$;
            CREATE TRIGGER test_financial_audit BEFORE INSERT ON dbo.DocumentAudit FOR EACH ROW EXECUTE FUNCTION dbo.fail_financial_opening();
            """);
        await Assert.ThrowsAsync<Npgsql.PostgresException>(()=>ShopOpeningStockService.ExecuteAsync(db,new(false,"MAIN",saved.Revision),Owner,Ct));
        Assert.IsFalse(await EnabledAsync(db));
        Assert.AreEqual(0,await CountAsync(db,"SELECT count(*) FROM dbo.InventoryLedger"));
        Assert.AreEqual(0,await CountAsync(db,"SELECT count(*) FROM dbo.OpeningBalance"));
        Assert.AreEqual(0,await CountAsync(db,"SELECT count(*) FROM dbo.FundTransaction"));
    });

    [TestMethod]
    public Task FinancialOpeningReconcilesPriorFundsByDifferenceAndRejectsOmittedInactiveBalance() => WithShopAsync(async db=>
    {
        await ProductAsync(db,2,4);
        var account=await db.ExecuteScalarAsync<long>("SELECT min(Id) FROM dbo.FundAccount");
        var month=new DateOnly(DateTime.Today.Year,DateTime.Today.Month,1);
        await db.ExecuteAsync("""
            INSERT INTO dbo.FundTransaction(TransactionKey,FundAccountId,Direction,Amount,SourceType,SourceId,OccurredOnUtc,IdempotencyKey,CreatedBy,BalanceAfter)
            VALUES(gen_random_uuid(),@account,1,10,'ManualReceipt',gen_random_uuid(),@occurred,'test-prior-fund',@owner,10);
            UPDATE dbo.FundAccount SET IsActive=false WHERE Id=@account;
            """,new {account,occurred=DateTime.SpecifyKind(month.AddDays(-2).ToDateTime(TimeOnly.MinValue),DateTimeKind.Utc),owner=Owner});
        var draft=ReadyFinance(await ShopOpeningStockService.GetDraftAsync(db,Ct));
        draft=draft with {Lines=draft.Lines.Select(l=>l with {Quantity=2,UnitCost=4,Confirmed=true}).ToArray(),Finance=draft.Finance! with {Equity=8}};
        var saved=await ShopOpeningStockService.SaveDraftAsync(db,draft,Owner,Ct);
        Assert.AreEqual("opening_inactive_fund",(await Assert.ThrowsAsync<ShopOperationException>(()=>ShopOpeningStockService.PreviewDraftAsync(db,new(true,"MAIN",saved.Revision),Ct))).Type);
        await db.ExecuteAsync("UPDATE dbo.FundAccount SET IsActive=true WHERE Id=@account",new {account});
        draft=ReadyFinance(await ShopOpeningStockService.GetDraftAsync(db,Ct));
        draft=draft with {Finance=draft.Finance! with {Funds=draft.Finance.Funds.Select(l=>l with {Amount=l.AccountId==account?15:0}).ToArray(),NoFunds=false,Equity=23}};
        saved=await ShopOpeningStockService.SaveDraftAsync(db,draft,Owner,Ct);
        var preview=await ShopOpeningStockService.PreviewDraftAsync(db,new(true,"MAIN",saved.Revision),Ct);
        Assert.AreEqual(15m,preview.Finance!.Funds);
        await ShopOpeningStockService.ExecuteAsync(db,new(false,"MAIN",saved.Revision),Owner,Ct);
        Assert.AreEqual(5m,await db.ExecuteScalarAsync<decimal>("SELECT Amount FROM dbo.FundTransaction WHERE SourceType='Opening'"));
        Assert.AreEqual(15m,await db.ExecuteScalarAsync<decimal>("SELECT sum(CASE Direction WHEN 1 THEN Amount ELSE -Amount END) FROM dbo.FundTransaction WHERE FundAccountId=@account",new {account}));
        Assert.AreEqual(0m,await db.ExecuteScalarAsync<decimal>("SELECT sum(Debit-Credit) FROM dbo.OpeningBalance"));
    });
}
