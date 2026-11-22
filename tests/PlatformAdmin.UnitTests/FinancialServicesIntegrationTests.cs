using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Dapper;
using eShop.Platform.Finance;
using eShop.PlatformAdmin.API;
using eShop.Shop.API;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.Configuration;
using Npgsql;

namespace PlatformAdmin.UnitTests;

public sealed partial class ShopApplicationTests
{
    [TestMethod]
    public Task FinancialServicesRealScopedAdvisorReviewsWithoutStaffRolePostingOrEnabling()=>WithCommerceAsync(async(_,db,id,config)=>
    {
        var ct=CancellationToken.None;
        await ShopSchemaMigrator.EnsureAsync(db,ct);
        var owner=await db.ExecuteScalarAsync<Guid>("SELECT OwnerGlobalPersonId FROM dbo.ShopInstance WHERE Id=1");
        var advisor=await OwnerAsync();
        var date=DateOnly.FromDateTime(DateTime.UtcNow.AddHours(8));
        var original=await ShopVouchers.DraftAsync(db,owner,new(Guid.NewGuid(),date,[new("1001",100,0),new("1122",0,100)],"隔离验收，资本投入科目核查"),ct);
        original=await ShopVouchers.PostDraftAsync(db,owner,original.Header.VoucherKey,Guid.NewGuid().ToString(),ct);
        await db.ExecuteAsync("UPDATE dbo.ShopInstance SET InventoryEnabled=false,WriteMode=1");
        var correction=await ShopVouchers.SubmitCorrectionAsync(db,owner,new(Guid.NewGuid(),original.Header.VoucherKey,date,"隔离原单核查为资本投入","独立测试资料",[new("1122",100,0),new("3101",0,100)]),ct);
        var context=new FinancialServiceContext(new HostedShopRuntime(config,Repository,new TestHostEnvironment()));
        var service=new FinancialServices(config,context);
        await service.Register(owner,new(advisor.ToString(),"隔离顾问","凭证复核",true),ct);
        Assert.IsNull(await ShopStaffAuthorization.GetRoleAsync(db,advisor,ct));
        var item=await service.Create(id,owner,new(Guid.NewGuid(),"更正复核","本机隔离测试，不入账",original.Header.VoucherKey,correction.CorrectionKey),ct);
        item=await service.Grant(id,item.Id,owner,new(item.Version,advisor,true,[],true,DateTimeOffset.UtcNow.AddHours(1)),ct);
        Assert.AreEqual(correction.CorrectionKey,(await service.Material(item.Id,advisor,ct)).Correction!.CorrectionKey);
        var count=await db.ExecuteScalarAsync<long>("SELECT count(*) FROM dbo.Voucher");
        var funds=await db.ExecuteScalarAsync<long>("SELECT count(*) FROM dbo.FundTransaction");
        item=await service.Review(item.Id,advisor,new(item.Version,correction.Version,true,"独立核查通过，待店主确认。"),ct);
        var after=(await ShopVouchers.CorrectionsAsync(db,original.Header.VoucherKey,ct)).Single();
        Assert.AreEqual("Approved",after.State);Assert.AreEqual(advisor,after.ReviewedBy);Assert.IsNull(after.ResultVoucherKey);
        Assert.AreEqual(count,await db.ExecuteScalarAsync<long>("SELECT count(*) FROM dbo.Voucher"));
        Assert.AreEqual(funds,await db.ExecuteScalarAsync<long>("SELECT count(*) FROM dbo.FundTransaction"));
        Assert.IsFalse(await db.ExecuteScalarAsync<bool>("SELECT InventoryEnabled FROM dbo.ShopInstance WHERE Id=1"));
        Assert.AreEqual(1,await db.ExecuteScalarAsync<int>("SELECT WriteMode FROM dbo.ShopInstance WHERE Id=1"));
        Assert.AreEqual(JsonSerializer.Serialize(original.Header),JsonSerializer.Serialize((await ShopVouchers.DetailAsync(db,original.Header.VoucherKey,ct)).Header));
        Assert.IsNull(await ShopStaffAuthorization.GetRoleAsync(db,advisor,ct));
        // An administrator does not gain owner or advisor access. Roster registration is separately privileged.
        await using var app=await TestAppAsync(selfHostingSettings:config.AsEnumerable(),financialServices:true);
        using var client=app.GetTestClient();
        using(var anonymous=await client.GetAsync($"/api/financial-services/shops/{id}"))Assert.AreEqual(HttpStatusCode.Unauthorized,anonymous.StatusCode);
        client.DefaultRequestHeaders.Add("X-Test-User","shop-platform-admin");client.DefaultRequestHeaders.Add("X-Test-Person",Guid.NewGuid().ToString());
        using(var adminRead=await client.GetAsync($"/api/financial-services/shops/{id}"))Assert.AreEqual(HttpStatusCode.Forbidden,adminRead.StatusCode);
        using(var adminInbox=await client.GetAsync("/api/financial-services/inbox"))Assert.AreEqual(HttpStatusCode.Forbidden,adminInbox.StatusCode);
        client.DefaultRequestHeaders.Remove("X-Test-User");client.DefaultRequestHeaders.Add("X-Test-User","customer");
        client.DefaultRequestHeaders.Remove("X-Test-Person");client.DefaultRequestHeaders.Add("X-Test-Person",owner.ToString());
        using(var forbiddenRoster=await client.PutAsJsonAsync("/api/financial-services/advisors",new FinancialAdvisorRegistration(advisor.ToString(),"越权","越权",true)))Assert.AreEqual(HttpStatusCode.Forbidden,forbiddenRoster.StatusCode);
        using(var ownCases=await client.GetAsync($"/api/financial-services/shops/{id}"))Assert.AreEqual(HttpStatusCode.OK,ownCases.StatusCode);
    });
}
