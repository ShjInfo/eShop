using Dapper;
using eShop.PlatformAdmin.API;
using eShop.Shop.API;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;
using Npgsql;

namespace PlatformAdmin.UnitTests;

public sealed partial class ShopApplicationTests
{
    private static async Task WithOpeningBridgeShopAsync(Func<NpgsqlConnection,int,IConfiguration,Guid,ShopOpeningDraft,Task> test,bool history=true)
    {
        var ct=CancellationToken.None;
        var application=await Repository.SubmitApplicationAsync("bridge-"+Guid.NewGuid(),Submit(),ct);
        var approved=await Repository.ReviewApplicationAsync(application.Id,Guid.NewGuid(),new(Shop(await OwnerAsync()),"隔离衔接测试"),true,ct);
        var id=approved.ShopId!.Value;
        await using(var platform=new NpgsqlConnection(ConnectionString))await platform.ExecuteAsync("UPDATE dbo.ShopApplication SET Status=2 WHERE Id=@Id",new{application.Id});
        var prefix="eshop_bridge_test_"+Guid.NewGuid().ToString("N")[..8];
        var config=new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string,string?>{
            ["ConnectionStrings:platformdb"]=ConnectionString,["ShopProvisioning:DatabasePrefix"]=prefix,
            ["ShopProvisioning:PlatformBaseUrl"]="https://platform.test",["Identity:Url"]="https://identity.test"}).Build();
        var database=ShopProvisioningService.DatabaseName(config,id);
        try
        {
            await new ShopProvisioningService(config,Repository,NullLogger<ShopProvisioningService>.Instance).InitializeAsync(id,ct);
            await using var db=new NpgsqlConnection(new NpgsqlConnectionStringBuilder(ConnectionString){Database=database}.ConnectionString);
            await db.OpenAsync(ct);await ShopSchemaMigrator.EnsureAsync(db,ct);
            var owner=await db.ExecuteScalarAsync<Guid>("SELECT OwnerGlobalPersonId FROM dbo.ShopInstance");
            await db.ExecuteAsync("INSERT INTO dbo.Product(Name,Price,StockQuantity,Published) VALUES('隔离库存',10,1,true); UPDATE dbo.ShopInstance SET WriteMode=0");
            var date=DateOnly.FromDateTime(DateTime.UtcNow.AddHours(8));
            // The historical receipt uses the real posting function; no stock opening or live shop is touched.
            var cash=await db.ExecuteScalarAsync<long>("SELECT Id FROM dbo.FundAccount WHERE Kind=0 ORDER BY Id LIMIT 1");
            if(history)await ShopFunds.RecordManualAsync(db,owner,1,Guid.NewGuid().ToString(),new(Guid.NewGuid(),cash,100000,
                OccurredOnUtc:new DateTimeOffset(date.ToDateTime(new TimeOnly(4,0)),TimeSpan.Zero),Remark:"投入本金"),ct);
            await db.ExecuteAsync("UPDATE dbo.ShopInstance SET WriteMode=1");
            var draft=await ShopOpeningStockService.GetDraftAsync(db,ct);
            var f=draft.Finance!;
            draft=draft with {OpeningDate=new(date.Year,date.Month,1),Lines=draft.Lines.Select(x=>x with {Quantity=1,UnitCost=81222.80m,Confirmed=true}).ToArray(),
                Finance=f with {Funds=f.Funds.Select(x=>x with {Amount=x.CurrentBalance,Confirmed=true}).ToArray(),FundsConfirmed=true,NoFunds=!history,
                    OrdersConfirmed=true,BalancesConfirmed=true,OtherConfirmed=true,EquityConfirmed=true,Equity=history?210122.80m:110122.80m,
                    Balances=[new(Guid.NewGuid(),"Receivable","隔离客户","OLD-1",32400,Confirmed:true)],
                    OtherItems=[new(Guid.NewGuid(),"AccruedExpense","隔离费用","OLD-2",3500,Confirmed:true)]}};
            draft=await ShopOpeningStockService.SaveDraftAsync(db,draft,owner,ct);
            await test(db,id,config,owner,draft);
        }
        finally
        {
            Assert.IsTrue(System.Text.RegularExpressions.Regex.IsMatch(database,"^eshop_bridge_test_[a-f0-9]{8}_[0-9]{10}$"));
            await using var master=new NpgsqlConnection(new NpgsqlConnectionStringBuilder(ConnectionString){Database="postgres",Pooling=false}.ConnectionString);
            await master.ExecuteAsync($"DROP DATABASE IF EXISTS \"{database}\" WITH (FORCE)");
        }
    }

    private static ShopOpeningBridgeRequest BridgeInput(ShopOpeningBridgeReport report,decimal cutoff=0)=>new(report.DraftRevision,
        new(report.BusinessFingerprint,report.DraftFingerprint,report.Funds.Select((x,i)=>new ShopOpeningBridgeFundInput(x.AccountId,i==0?cutoff:0,x.RecordedCurrent+(i==0?cutoff:0))).ToArray(),
            report.NonFundNetAssets+cutoff,true,true,"隔离原单与切点盘点核查，非真实业务"));

    private static async Task CorrectBridgeReceipt(NpgsqlConnection db,Guid owner,IConfiguration config)
    {
        var ct=CancellationToken.None;var control=new PlatformVoucherCorrectionControl(config);
        var original=await db.ExecuteScalarAsync<Guid>("SELECT VoucherKey FROM dbo.Voucher WHERE SourceType='ManualReceipt'");
        var date=DateOnly.FromDateTime(DateTime.UtcNow.AddHours(8));
        var item=await ShopVouchers.SubmitCorrectionAsync(db,owner,new(Guid.NewGuid(),original,date,"投入资本误记应收","隔离核查依据",
            [new("1122",100000,0),new("3101",0,100000)],"OwnerSelf"),ct,control);
        await ShopVouchers.PostCorrectionAsync(db,owner,item.CorrectionKey,new(item.Version),ct,control);
    }

    private static Task<string?> BridgeMoneySnapshot(NpgsqlConnection db)=>db.ExecuteScalarAsync<string>("""
        SELECT concat((SELECT md5(COALESCE(string_agg(row_to_json(t)::text,'' ORDER BY Id),'')) FROM dbo.FundTransaction t),':',
          (SELECT md5(COALESCE(string_agg(row_to_json(t)::text,'' ORDER BY Id),'')) FROM dbo.Voucher t),':',
          (SELECT count(*) FROM dbo.OpeningBalance),':',(SELECT InventoryEnabled::text FROM dbo.ShopInstance))
        """);

    [TestMethod]
    public Task OpeningBridge_LegacyEmptyShopStillOpensWithoutBridgeOrAudit()=>WithOpeningBridgeShopAsync(async(db,id,config,owner,draft)=>
    {
        var ct=CancellationToken.None;
        Assert.IsFalse((await ShopOpeningStockService.BridgeAsync(db,null,true,ct)).Eligible);
        var preview=await ShopOpeningStockService.PreviewDraftAsync(db,new(true,"MAIN",draft.Revision),ct);
        Assert.AreEqual(110122.80m,preview.Finance!.ExpectedEquity);
        await ShopOpeningStockService.ExecuteAsync(db,new(false,"MAIN",draft.Revision),owner,ct);
        Assert.IsTrue(await db.ExecuteScalarAsync<bool>("SELECT InventoryEnabled FROM dbo.ShopInstance"));
        Assert.AreEqual(0,await db.ExecuteScalarAsync<int>("SELECT count(*) FROM dbo.FundTransaction"));
        Assert.AreEqual(0m,await db.ExecuteScalarAsync<decimal>("SELECT sum(Debit-Credit) FROM dbo.OpeningBalance"));
    },false);

    [TestMethod]
    public Task OpeningBridge_ReadOnlyModelBlocksNatureIssueAndNeverTreatsCurrentFundsAsCutoff()=>WithOpeningBridgeShopAsync(async(db,id,config,owner,draft)=>
    {
        var before=await BridgeMoneySnapshot(db);var ct=CancellationToken.None;
        var report=await ShopOpeningStockService.BridgeAsync(db,null,true,ct);
        Assert.AreEqual(100000m,report.SubsequentFundNet);Assert.AreEqual(110122.80m,report.ExpectedOpeningEquity);
        Assert.AreEqual(210122.80m,report.DraftEquity);Assert.IsTrue(report.Vouchers.Single().NatureNeedsCheck);
        var request=BridgeInput(report);
        var preview=await ShopOpeningStockService.PreviewBridgeAsync(db,request,true,ct);
        Assert.IsFalse(preview.Eligible);Assert.IsTrue(preview.Blockers.Any(x=>x.Contains("科目")));
        await Assert.ThrowsExactlyAsync<ShopOperationException>(()=>ShopOpeningStockService.ConfirmBridgeAsync(db,request,owner,new PlatformOpeningBridgeAudit(config),ct));
        Assert.AreEqual(before,await BridgeMoneySnapshot(db));
        Assert.AreEqual(0,await db.ExecuteScalarAsync<int>("SELECT count(*) FROM dbo.DocumentAudit WHERE EntityType='InventoryOpeningBridge'"));
        var reader=new OpeningAiContextReader(new HostedShopRuntime(config,Repository,new TestHostEnvironment()),new PlatformVoucherCorrectionControl(config),new PlatformOpeningBridgeAudit(config));
        using var context=System.Text.Json.JsonDocument.Parse((await reader.ReadAsync(id,owner,ct)).Json);
        var bridge=context.RootElement.GetProperty("openingBridge");
        Assert.AreEqual(110122.80m,bridge.GetProperty("cutoffEquityReference").GetDecimal());
        Assert.AreEqual(100000m,bridge.GetProperty("SubsequentFundNet").GetDecimal());
        Assert.IsFalse(bridge.GetProperty("Eligible").GetBoolean());
        Assert.AreEqual("尚未支付费用",context.RootElement.GetProperty("money").EnumerateArray().Single(x=>x.GetProperty("Kind").GetString()=="AccruedExpense").GetProperty("name").GetString());
        Assert.DoesNotContain("隔离客户",context.RootElement.GetRawText());
        Assert.DoesNotContain("隔离费用",context.RootElement.GetRawText());
        await Assert.ThrowsExactlyAsync<AiGuidanceException>(()=>reader.ReadAsync(id,Guid.NewGuid(),ct));
        // A posted but unrelated/wrong-direction correction is not proof that the original issue was resolved.
        var original=report.Vouchers.Single().VoucherKey;var control=new PlatformVoucherCorrectionControl(config);
        var wrong=await ShopVouchers.SubmitCorrectionAsync(db,owner,new(Guid.NewGuid(),original,DateOnly.FromDateTime(DateTime.UtcNow.AddHours(8)),
            "隔离错误方向", "隔离测试依据",[new("3101",100000,0),new("1122",0,100000)],"OwnerSelf"),ct,control);
        await ShopVouchers.PostCorrectionAsync(db,owner,wrong.CorrectionKey,new(wrong.Version),ct,control);
        var unresolved=await ShopOpeningStockService.BridgeAsync(db,null,true,ct);
        Assert.IsTrue(unresolved.Blockers.Any(x=>x.Contains("科目")));
    });

    [TestMethod]
    [DataRow(0)]
    [DataRow(500)]
    public Task OpeningBridge_IsolatedApplyPreservesOriginalReceiptAndCountsCutoffOnlyOnce(int cutoff)=>WithOpeningBridgeShopAsync(async(db,id,config,owner,draft)=>
    {
        var ct=CancellationToken.None;await CorrectBridgeReceipt(db,owner,config);
        var original=await db.ExecuteScalarAsync<string>("SELECT row_to_json(t)::text FROM dbo.Voucher t WHERE SourceType='ManualReceipt'");
        var report=await ShopOpeningStockService.BridgeAsync(db,null,true,ct);var request=BridgeInput(report,cutoff);
        var before=await BridgeMoneySnapshot(db);var audit=new PlatformOpeningBridgeAudit(config);
        Assert.IsTrue((await ShopOpeningStockService.PreviewBridgeAsync(db,request,true,ct)).Eligible);
        await ShopOpeningStockService.ConfirmBridgeAsync(db,request,owner,audit,ct);
        await ShopOpeningStockService.ConfirmBridgeAsync(db,request,owner,audit,ct);
        Assert.AreEqual(before,await BridgeMoneySnapshot(db));
        Assert.AreEqual(1,await db.ExecuteScalarAsync<int>("SELECT count(*) FROM dbo.DocumentAudit WHERE EntityType='InventoryOpeningBridge'"));
        var preview=await ShopOpeningStockService.PreviewDraftAsync(db,new(true,"MAIN",draft.Revision),ct);
        Assert.AreEqual(110122.80m+cutoff,preview.Finance!.ExpectedEquity);Assert.AreEqual(0m,preview.Finance.Difference);
        await Assert.ThrowsExactlyAsync<ShopOperationException>(()=>ShopOpeningStockService.ExecuteAsync(db,new(false,"MAIN",draft.Revision),owner,ct));
        // Formal activation is exercised only in this uniquely named disposable database.
        await ShopOpeningStockService.ExecuteAsync(db,new(false,"MAIN",draft.Revision),owner,ct,audit);
        await ShopOpeningStockService.ExecuteAsync(db,new(false,"MAIN",draft.Revision),owner,ct,audit);
        Assert.AreEqual(100000m+cutoff,await db.ExecuteScalarAsync<decimal>("SELECT sum(CASE Direction WHEN 1 THEN Amount ELSE -Amount END) FROM dbo.FundTransaction"));
        Assert.AreEqual(cutoff==0?1:2,await db.ExecuteScalarAsync<int>("SELECT count(*) FROM dbo.FundTransaction"));
        Assert.AreEqual(2,await db.ExecuteScalarAsync<int>("SELECT count(*) FROM dbo.Voucher"));
        Assert.AreEqual(original,await db.ExecuteScalarAsync<string>("SELECT row_to_json(t)::text FROM dbo.Voucher t WHERE SourceType='ManualReceipt'"));
        Assert.AreEqual(0m,await db.ExecuteScalarAsync<decimal>("SELECT sum(Debit-Credit) FROM dbo.OpeningBalance"));
        Assert.AreEqual(110122.80m+cutoff,await db.ExecuteScalarAsync<decimal>("SELECT b.Credit FROM dbo.OpeningBalance b JOIN dbo.Account a ON a.Id=b.AccountId WHERE a.AccountCode='3999'"));
        if(cutoff!=0)Assert.AreEqual(draft.OpeningDate,await db.ExecuteScalarAsync<DateOnly>("SELECT (OccurredOnUtc AT TIME ZONE 'Asia/Shanghai')::date FROM dbo.FundTransaction WHERE SourceType='Opening'"));
        await using var platform=new NpgsqlConnection(config.GetConnectionString("platformdb"));
        Assert.AreEqual(4,await platform.ExecuteScalarAsync<int>("SELECT count(*) FROM dbo.OpeningBridgeAudit WHERE ShopId=@id",new{id}));
    });

    [TestMethod]
    public Task OpeningBridge_RejectsStaleFactsWrongBalancesAndNonOwnerAndInvalidatesOnSave()=>WithOpeningBridgeShopAsync(async(db,id,config,owner,draft)=>
    {
        var ct=CancellationToken.None;await CorrectBridgeReceipt(db,owner,config);
        var report=await ShopOpeningStockService.BridgeAsync(db,null,true,ct);var request=BridgeInput(report);var audit=new PlatformOpeningBridgeAudit(config);
        var bad=request with {Input=request.Input with {OpeningEquity=210122.80m}};
        Assert.IsFalse((await ShopOpeningStockService.PreviewBridgeAsync(db,bad,true,ct)).Eligible);
        bad=request with {Input=request.Input with {Funds=request.Input.Funds.Select(x=>x with {CurrentActual=1}).ToArray()}};
        Assert.IsFalse((await ShopOpeningStockService.PreviewBridgeAsync(db,bad,true,ct)).Eligible);
        await Assert.ThrowsExactlyAsync<ShopOperationException>(()=>ShopOpeningStockService.ConfirmBridgeAsync(db,request,Guid.NewGuid(),audit,ct));
        await Assert.ThrowsExactlyAsync<ShopOperationException>(()=>ShopOpeningStockService.ConfirmBridgeAsync(db,request,owner,null,ct));
        await ShopOpeningStockService.ConfirmBridgeAsync(db,request,owner,audit,ct);
        var loaded=await ShopOpeningStockService.GetDraftAsync(db,ct);Assert.IsNotNull(loaded.Bridge);
        await ShopOpeningStockService.SaveDraftAsync(db,loaded,owner,ct);
        Assert.IsNull((await ShopOpeningStockService.GetDraftAsync(db,ct)).Bridge);
        await Assert.ThrowsExactlyAsync<ShopOperationException>(()=>ShopOpeningStockService.ConfirmBridgeAsync(db,request,owner,audit,ct));
        request=BridgeInput(await ShopOpeningStockService.BridgeAsync(db,null,true,ct));
        await ShopOpeningStockService.ConfirmBridgeAsync(db,request,owner,audit,ct);
        await db.ExecuteAsync("UPDATE dbo.Product SET Price=Price+1");
        Assert.IsNull((await ShopOpeningStockService.GetDraftAsync(db,ct)).Bridge);
        Assert.IsFalse((await ShopOpeningStockService.PreviewBridgeAsync(db,request,true,ct)).Eligible);
        var immutable=await Assert.ThrowsExactlyAsync<PostgresException>(()=>db.ExecuteAsync("UPDATE dbo.FundTransaction SET OccurredOnUtc=OccurredOnUtc+interval '1 day'"));
        Assert.AreEqual("55000",immutable.SqlState);
        await db.ExecuteAsync("UPDATE dbo.FundAccount SET Kind=1 WHERE Id=(SELECT FundAccountId FROM dbo.FundTransaction LIMIT 1)");
        var inconsistent=await ShopOpeningStockService.BridgeAsync(db,null,true,ct);
        Assert.IsTrue(inconsistent.Blockers.Any(x=>x.Contains("北京时间")));
    });

    private sealed class BridgeAuditFailure(IShopOpeningBridgeAudit inner,string phase):IShopOpeningBridgeAudit
    {
        public Task RecordAsync(NpgsqlConnection db,NpgsqlTransaction? tx,Guid actor,string action,long revision,ShopOpeningBridgeConfirmation confirmation,string currentPhase,CancellationToken ct)=>
            currentPhase==phase?throw new InvalidOperationException("isolated audit failure"):inner.RecordAsync(db,tx,actor,action,revision,confirmation,currentPhase,ct);
    }

    [TestMethod]
    public Task OpeningBridge_AuditFailureRollsBackAndCommittedReceiptCanBeRetried()=>WithOpeningBridgeShopAsync(async(db,id,config,owner,draft)=>
    {
        var ct=CancellationToken.None;await CorrectBridgeReceipt(db,owner,config);
        var request=BridgeInput(await ShopOpeningStockService.BridgeAsync(db,null,true,ct));var audit=new PlatformOpeningBridgeAudit(config);
        var before=await BridgeMoneySnapshot(db);
        await Assert.ThrowsExactlyAsync<InvalidOperationException>(()=>ShopOpeningStockService.ConfirmBridgeAsync(db,request,owner,new BridgeAuditFailure(audit,"Prepared"),ct));
        Assert.IsFalse((await ShopOpeningStockService.BridgeAsync(db,null,true,ct)).Confirmed);
        await Assert.ThrowsExactlyAsync<InvalidOperationException>(()=>ShopOpeningStockService.ConfirmBridgeAsync(db,request,owner,new BridgeAuditFailure(audit,"Committed"),ct));
        await ShopOpeningStockService.ConfirmBridgeAsync(db,request,owner,audit,ct);
        await Assert.ThrowsExactlyAsync<InvalidOperationException>(()=>ShopOpeningStockService.ExecuteAsync(db,new(false,"MAIN",draft.Revision),owner,ct,new BridgeAuditFailure(audit,"Prepared")));
        Assert.AreEqual(before,await BridgeMoneySnapshot(db));
        await Assert.ThrowsExactlyAsync<InvalidOperationException>(()=>ShopOpeningStockService.ExecuteAsync(db,new(false,"MAIN",draft.Revision),owner,ct,new BridgeAuditFailure(audit,"Committed")));
        await ShopOpeningStockService.ExecuteAsync(db,new(false,"MAIN",draft.Revision),owner,ct,audit);
        Assert.AreEqual(1,await db.ExecuteScalarAsync<int>("SELECT count(*) FROM dbo.FundTransaction"));
        Assert.AreEqual(1,await db.ExecuteScalarAsync<int>("SELECT count(*) FROM dbo.DocumentAudit WHERE EntityType='InventoryOpening' AND Action='Apply'"));
        await using var platform=new NpgsqlConnection(config.GetConnectionString("platformdb"));
        Assert.AreEqual(4,await platform.ExecuteScalarAsync<int>("SELECT count(*) FROM dbo.OpeningBridgeAudit WHERE ShopId=@id",new{id}));
    });
}
