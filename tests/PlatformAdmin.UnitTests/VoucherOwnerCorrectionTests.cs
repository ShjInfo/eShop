using System.Text.Json;
using Dapper;
using eShop.PlatformAdmin.API;
using eShop.Shop.API;
using Microsoft.Extensions.Configuration;
using Npgsql;

namespace PlatformAdmin.UnitTests;

public sealed partial class ShopApplicationTests
{
    [TestMethod]
    public Task VoucherOwnerCorrectionSelfPostsOnceWithDualAuditAndNoCashChange()=>WithCommerceAsync(async(_,db,id,config)=>
    {
        var ct=CancellationToken.None;
        await ShopSchemaMigrator.EnsureAsync(db,ct);
        var owner=await db.ExecuteScalarAsync<Guid>("SELECT OwnerGlobalPersonId FROM dbo.ShopInstance WHERE Id=1");
        var date=DateOnly.FromDateTime(DateTime.UtcNow.AddHours(8));
        var original=await ShopVouchers.DraftAsync(db,owner,new(Guid.NewGuid(),date,[new("1001",100,0),new("1122",0,100)],"隔离自主更正"),ct);
        original=await ShopVouchers.PostDraftAsync(db,owner,original.Header.VoucherKey,Guid.NewGuid().ToString(),ct);
        await db.ExecuteAsync("UPDATE dbo.ShopInstance SET InventoryEnabled=false,WriteMode=1");
        var control=new PlatformVoucherCorrectionControl(config);
        Assert.AreEqual("OwnerSelf",(await control.PolicyAsync(db,null,ct)).DefaultMode);
        var input=new ShopVoucherCorrectionSubmit(Guid.NewGuid(),original.Header.VoucherKey,date,"资本投入科目误记","隔离原单依据",[new("1122",100,0),new("3101",0,100)],"OwnerSelf");
        // Platform unavailable: neither the shop request nor an adjustment may commit.
        await Assert.ThrowsExactlyAsync<InvalidOperationException>(()=>ShopVouchers.SubmitCorrectionAsync(db,owner,input,ct,new FailedCorrectionAudit(control)));
        Assert.AreEqual(0,(await ShopVouchers.CorrectionsAsync(db,original.Header.VoucherKey,ct)).Length);
        var item=await ShopVouchers.SubmitCorrectionAsync(db,owner,input,ct,control);
        Assert.AreEqual("AwaitingOwner",item.State);Assert.IsNull(item.ReviewedBy);
        Assert.AreEqual(JsonSerializer.Serialize(item),JsonSerializer.Serialize(await ShopVouchers.SubmitCorrectionAsync(db,owner,input,ct,control)));
        await Assert.ThrowsExactlyAsync<ShopOperationException>(()=>ShopVouchers.PostCorrectionAsync(db,Guid.NewGuid(),item.CorrectionKey,new(item.Version),ct,control));
        await Assert.ThrowsExactlyAsync<ShopOperationException>(()=>ShopVouchers.PostCorrectionAsync(db,owner,item.CorrectionKey,new(99),ct,control));
        var accountant=Guid.NewGuid();
        await db.ExecuteAsync("INSERT INTO dbo.ShopStaff(GlobalPersonId,Role) VALUES(@accountant,'Accountant')",new{accountant});
        Assert.AreEqual("Accountant",(await control.PolicyAsync(db,null,ct)).DefaultMode);
        await Assert.ThrowsExactlyAsync<ShopOperationException>(()=>ShopVouchers.PostCorrectionAsync(db,owner,item.CorrectionKey,new(item.Version),ct,control));
        await db.ExecuteAsync("UPDATE dbo.ShopStaff SET IsActive=false WHERE GlobalPersonId=@accountant",new{accountant});
        await Assert.ThrowsExactlyAsync<InvalidOperationException>(()=>ShopVouchers.PostCorrectionAsync(db,owner,item.CorrectionKey,new(item.Version),ct,new FailedCorrectionAudit(control)));
        Assert.AreEqual(1,await db.ExecuteScalarAsync<int>("SELECT count(*) FROM dbo.Voucher"));
        var posted=await ShopVouchers.PostCorrectionAsync(db,owner,item.CorrectionKey,new(item.Version),ct,control);
        Assert.AreEqual("Posted",posted.State);Assert.IsNull(posted.ReviewedBy);
        Assert.AreEqual(posted.ResultVoucherKey,(await ShopVouchers.PostCorrectionAsync(db,owner,item.CorrectionKey,new(item.Version),ct,control)).ResultVoucherKey);
        Assert.AreEqual(2,await db.ExecuteScalarAsync<int>("SELECT count(*) FROM dbo.Voucher"));
        Assert.AreEqual(2,await db.ExecuteScalarAsync<int>("SELECT count(*) FROM dbo.DocumentAudit WHERE EntityType='VoucherCorrection'"));
        Assert.AreEqual(JsonSerializer.Serialize(original),JsonSerializer.Serialize(await ShopVouchers.DetailAsync(db,original.Header.VoucherKey,ct)));
        Assert.AreEqual(0,await db.ExecuteScalarAsync<int>("SELECT count(*) FROM dbo.FundTransaction"));
        Assert.IsFalse(await db.ExecuteScalarAsync<bool>("SELECT InventoryEnabled FROM dbo.ShopInstance"));
        await using var platform=new NpgsqlConnection(config.GetConnectionString("platformdb"));
        Assert.AreEqual(4,await platform.ExecuteScalarAsync<int>("SELECT count(*) FROM dbo.VoucherCorrectionAudit WHERE ShopId=@id",new{id}));
    });

    [TestMethod]
    public Task VoucherOwnerCorrectionAccountantAndAdvisorPolicyCannotBypassIndependentReview()=>WithCommerceAsync(async(_,db,id,config)=>
    {
        var ct=CancellationToken.None;await ShopSchemaMigrator.EnsureAsync(db,ct);
        var owner=await db.ExecuteScalarAsync<Guid>("SELECT OwnerGlobalPersonId FROM dbo.ShopInstance WHERE Id=1");
        var date=DateOnly.FromDateTime(DateTime.UtcNow.AddHours(8));
        var original=await ShopVouchers.DraftAsync(db,owner,new(Guid.NewGuid(),date,[new("1001",20,0),new("1122",0,20)]),ct);
        await ShopVouchers.PostDraftAsync(db,owner,original.Header.VoucherKey,Guid.NewGuid().ToString(),ct);
        var control=new PlatformVoucherCorrectionControl(config);
        var accountant=Guid.NewGuid();await db.ExecuteAsync("INSERT INTO dbo.ShopStaff(GlobalPersonId,Role) VALUES(@accountant,'Accountant')",new{accountant});
        var input=new ShopVoucherCorrectionSubmit(Guid.NewGuid(),original.Header.VoucherKey,date,"科目核查","隔离依据",[new("1122",20,0),new("3101",0,20)]);
        await Assert.ThrowsExactlyAsync<ShopOperationException>(()=>ShopVouchers.SubmitCorrectionAsync(db,owner,input with{ReviewMode="OwnerSelf"},ct,control));
        var item=await ShopVouchers.SubmitCorrectionAsync(db,owner,input,ct,control);
        Assert.AreEqual("Accountant",item.ReviewMode);
        await Assert.ThrowsExactlyAsync<ShopOperationException>(()=>ShopVouchers.PostCorrectionAsync(db,owner,item.CorrectionKey,new(item.Version),ct,control));
        await Assert.ThrowsExactlyAsync<ShopOperationException>(()=>ShopVouchers.ReviewCorrectionAsync(db,owner,item.CorrectionKey,new(item.Version,true,"本人不能复核"),ct,control));
        item=await ShopVouchers.ReviewCorrectionAsync(db,accountant,item.CorrectionKey,new(item.Version,false,"隔离退回"),ct,control);
        var advisor=await OwnerAsync();
        var service=new FinancialServices(config,new FinancialServiceContext(new HostedShopRuntime(config,Repository,new TestHostEnvironment()),control));
        await service.Register(owner,new(advisor.ToString(),"顾问","独立复核",true),ct);
        var c=await service.Create(id,owner,new(Guid.NewGuid(),"咨询","隔离政策验收"),ct);
        Assert.IsFalse((await control.PolicyAsync(db,null,ct)).HasAdvisorService);
        c=await service.Grant(id,c.Id,owner,new(c.Version,advisor,false,[],false,DateTimeOffset.UtcNow.AddHours(1)),ct);
        var policy=await control.PolicyAsync(db,null,ct);Assert.IsTrue(policy.HasAdvisorService);Assert.AreEqual("Accountant",policy.DefaultMode);
        await db.ExecuteAsync("UPDATE dbo.ShopStaff SET IsActive=false WHERE GlobalPersonId=@accountant",new{accountant});
        Assert.AreEqual("Advisor",(await control.PolicyAsync(db,null,ct)).DefaultMode);
        item=await ShopVouchers.SubmitCorrectionAsync(db,owner,input with{CorrectionKey=Guid.NewGuid(),ReviewMode="Advisor"},ct,control);
        await Assert.ThrowsExactlyAsync<ShopOperationException>(()=>ShopVouchers.ReviewCorrectionAsync(db,accountant,item.CorrectionKey,new(item.Version,true,"绕过顾问"),ct,control));
        var reviewCase=await service.Create(id,owner,new(Guid.NewGuid(),"顾问独立复核","隔离复核",original.Header.VoucherKey,item.CorrectionKey),ct);
        reviewCase=await service.Grant(id,reviewCase.Id,owner,new(reviewCase.Version,advisor,true,[],true,DateTimeOffset.UtcNow.AddHours(1)),ct);
        await service.Review(reviewCase.Id,advisor,new(reviewCase.Version,item.Version,true,"已核对原单，待店主确认"),ct);
        item=(await ShopVouchers.CorrectionsAsync(db,original.Header.VoucherKey,ct)).Single(x=>x.CorrectionKey==item.CorrectionKey);
        Assert.AreEqual("Approved",item.State);
        Assert.AreEqual(1,await db.ExecuteScalarAsync<int>("SELECT count(*) FROM dbo.Voucher"));
    });

    private sealed class FailedCorrectionAudit(IShopVoucherCorrectionControl inner):IShopVoucherCorrectionControl
    {
        public Task<ShopVoucherCorrectionPolicy> PolicyAsync(NpgsqlConnection db,NpgsqlTransaction? tx,CancellationToken ct)=>inner.PolicyAsync(db,tx,ct);
        public Task AuditAsync(NpgsqlConnection db,NpgsqlTransaction? tx,Guid actor,string action,ShopVoucherCorrection item,string phase,CancellationToken ct)=>throw new InvalidOperationException("isolated platform audit failure");
    }
}
