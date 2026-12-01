using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Nodes;
using Dapper;
using eShop.Shop.API;
using Microsoft.AspNetCore.TestHost;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Npgsql;

namespace Shop.FunctionalTests;

public sealed partial class ShopOperationsRouteTests
{
    [TestMethod]
    public Task TaskCouponsCheckInQuotaPaymentProgressAndWalletIsolation() => WithShopsAsync(async fixture =>
    {
        await using var host=await OpenHostedAsync(fixture);
        using var client=host.GetTestClient();
        await using var db=new NpgsqlConnection(fixture.FirstShop);
        var member=Guid.NewGuid();
        var other=Guid.NewGuid();
        await db.ExecuteAsync("INSERT INTO dbo.Customer(GlobalPersonId) VALUES(@member),(@other)",new {member,other});
        var now=DateTimeOffset.UtcNow;
        const string root="/api/hosted-shops/1";
        var (product,warehouse)=await SeedRealTimeProductAsync(db,3);
        await Send(HttpMethod.Post,root+"/api/shop/pos/terminals",Owner,new PosTerminalInput(Guid.NewGuid(),"F7",warehouse),"terminal");
        await Campaign("DAILY","sign_in",1,"daily",1);
        await Campaign("FIRST","first_order",1,"once",0);
        await Campaign("TWICE","order_count",2,"weekly",0);
        await Campaign("REVIEW","review",1,"monthly",0);
        await Campaign("INVITE","invite",1,"once",0);
        await Send(HttpMethod.Post,root+"/api/tasks",Owner,new {code="TWICE",name="消费两次",kind="order_count",threshold=3,period="weekly",couponCode="TWICE",enabled=true});
        await Send(HttpMethod.Post,root+"/api/tasks",Owner,new {code="TWICE",name="消费两次",kind="order_count",threshold=2,period="weekly",couponCode="TWICE",enabled=true});
        await Send(HttpMethod.Post,root+"/commerce/tasks/sign-in",member);
        await Send(HttpMethod.Post,root+"/commerce/tasks/sign-in",member);
        await Send(HttpMethod.Post,root+"/commerce/tasks/sign-in",other);
        Assert.AreEqual(1,await Grants("DAILY"));
        var stats=await Send(HttpMethod.Get,root+"/api/tasks/statistics",Owner);
        Assert.AreEqual(1L,stats.EnumerateArray().Single(row=>row.GetProperty("code").GetString()=="DAILY").GetProperty("issued").GetInt64());
        Assert.AreEqual(1,(await Send(HttpMethod.Get,root+"/commerce/tasks/wallet",member)).GetArrayLength());
        using(var denied=await SendAsync(client,HttpMethod.Get,root+"/api/tasks/templates",member,null))
            Assert.AreEqual(HttpStatusCode.Forbidden,denied.StatusCode);
        var ownerTasks=await Send(HttpMethod.Get,root+"/api/tasks",Owner);
        Assert.IsTrue(ownerTasks.EnumerateArray().Any(row=>row.GetProperty("task").GetProperty("code").GetString()=="DAILY"));
        var templates=await Send(HttpMethod.Get,root+"/api/tasks/templates",Owner);
        var daily=templates.EnumerateArray().Single(row=>row.GetProperty("template").GetProperty("code").GetString()=="DAILY");
        var edit=JsonNode.Parse(daily.GetProperty("template").GetRawText())!;
        edit["name"]="停发但保留已发券";
        edit["totalLimit"]=5;
        edit["issuanceEnabled"]=false;
        using(var deniedWrite=await SendAsync(client,HttpMethod.Put,root+"/api/tasks/templates/DAILY",member,edit))
            Assert.AreEqual(HttpStatusCode.Forbidden,deniedWrite.StatusCode);
        await Send(HttpMethod.Put,root+"/api/tasks/templates/DAILY",Owner,edit);
        var third=Guid.NewGuid();
        await Send(HttpMethod.Post,root+"/commerce/tasks/sign-in",third);
        Assert.AreEqual(1,await Grants("DAILY"));
        await Send(HttpMethod.Post,root+"/api/tasks",Owner,new {code="DAILY",name="停用签到",kind="sign_in",threshold=1,period="daily",couponCode="DAILY",enabled=false});
        edit["issuanceEnabled"]=true;
        await Send(HttpMethod.Put,root+"/api/tasks/templates/DAILY",Owner,edit);
        await Send(HttpMethod.Post,root+"/commerce/tasks/sign-in",Guid.NewGuid());
        Assert.AreEqual(1,await Grants("DAILY"));
        edit["issuanceEnabled"]=false;
        await Send(HttpMethod.Put,root+"/api/tasks/templates/DAILY",Owner,edit);
        var existing=(await Send(HttpMethod.Get,root+"/commerce/tasks/wallet",member)).EnumerateArray().Single();
        Assert.AreEqual("unused",existing.GetProperty("status").GetString());
        Assert.AreEqual(0,(await Send(HttpMethod.Get,root+"/commerce/tasks/wallet",other)).GetArrayLength());
        Assert.AreEqual(0,(await Send(HttpMethod.Get,"/api/hosted-shops/2/commerce/tasks/wallet",member)).GetArrayLength());

        var paid1=await Payment();
        await Event("payment",paid1);
        Assert.AreEqual(1,await Grants("FIRST"));
        Assert.AreEqual(0,await Grants("TWICE"));
        await Payment();
        Assert.AreEqual(1,await Grants("FIRST"));
        Assert.AreEqual(1,await Grants("TWICE"));
        var invite=(await Send(HttpMethod.Post,root+"/commerce/tasks/invite",member)).GetGuid();
        await Send(HttpMethod.Post,root+$"/commerce/tasks/invite/{invite}",other);
        var invitedOrder=await db.ExecuteScalarAsync<long>("""
            INSERT INTO dbo.ShopOrder(PlatformOrderGroupKey,PlatformShopOrderKey,GlobalPersonId,CustomerId,OrderNumber,CurrencyCode,Subtotal,PayableAmount,PaymentStatus)
            VALUES(gen_random_uuid(),gen_random_uuid(),@other,(SELECT Id FROM dbo.Customer WHERE GlobalPersonId=@other),'F7-invited','CNY',10,10,2) RETURNING Id
            """,new {other});
        await db.ExecuteAsync("SELECT dbo.shop_task_payment(@invitedOrder,now())",new {invitedOrder});
        await db.ExecuteAsync("SELECT dbo.shop_task_payment(@invitedOrder,now())",new {invitedOrder});
        Assert.AreEqual(1,await Grants("INVITE"));
        var review=Guid.NewGuid();
        await Event("review",review);
        await Event("review",review);
        Assert.AreEqual(1,await Grants("REVIEW"));
        var wallet=await Send(HttpMethod.Get,root+"/commerce/tasks/wallet",member);
        var grant=wallet.EnumerateArray().Single(row=>row.GetProperty("taskName").GetString()=="停用签到").GetProperty("code").GetString();
        var platformQuote=await ShopPos.QuoteClaimedCouponAsync(db,new PosCouponQuote(grant!,"P-"+Guid.NewGuid().ToString("N").ToUpperInvariant(),[new(product,1)]),Ct,member);
        Assert.AreEqual(2m,platformQuote.Discount);
        Assert.AreEqual(0,await db.ExecuteScalarAsync<int>("SELECT count(*) FROM dbo.MemberPointAccount"),"Platform task coupon quoting must not create shop marketing membership.");
        await Assert.ThrowsAsync<ShopOperationException>(async()=>await ShopPos.QuoteClaimedCouponAsync(db,new PosCouponQuote(grant!,null,[new(product,1)]),Ct,other));
        var cart=await Send(HttpMethod.Get,root+"/commerce/cart",member);
        cart=await Send(HttpMethod.Put,root+"/commerce/cart",member,new {productId=product,quantity=1,expectedRevision=cart.GetProperty("revision").GetInt64()});
        var revision=cart.GetProperty("revision").GetInt64();
        var quote=await Send(HttpMethod.Post,root+"/commerce/tasks/quote",member,new {code=grant,revision});
        Assert.AreEqual(2m,quote.GetDecimal());
        var requestId=Guid.NewGuid();
        await Send(HttpMethod.Post,root+"/commerce/checkout",member,new {requestId,revision,expectedTotal=8m,grantCode=grant,
            shipping=new {recipient="F7 fixture",phone="13000000000",address="fixture"}});
        Assert.AreEqual(1,await db.ExecuteScalarAsync<int>("SELECT count(*) FROM dbo.ShopCouponGrant WHERE UsedOrderId IS NOT NULL"));
        var usedHistory=(await Send(HttpMethod.Get,root+"/commerce/tasks/wallet",member)).EnumerateArray()
            .Single(row=>row.GetProperty("code").GetString()==grant).GetProperty("history");
        Assert.AreEqual(1,usedHistory.GetArrayLength());
        Assert.AreEqual(2m,usedHistory[0].GetProperty("discount").GetDecimal());
        Assert.AreEqual(JsonValueKind.Null,usedHistory[0].GetProperty("restoredOnUtc").ValueKind);
        await Send(HttpMethod.Post,root+$"/commerce/orders/{requestId}/cancel",member);
        Assert.AreEqual(0,await db.ExecuteScalarAsync<int>("SELECT count(*) FROM dbo.ShopCouponGrant WHERE UsedOrderId IS NOT NULL"));
        var restoredHistory=(await Send(HttpMethod.Get,root+"/commerce/tasks/wallet",member)).EnumerateArray()
            .Single(row=>row.GetProperty("code").GetString()==grant).GetProperty("history");
        Assert.AreEqual(1,restoredHistory.GetArrayLength());
        Assert.AreEqual(JsonValueKind.String,restoredHistory[0].GetProperty("restoredOnUtc").ValueKind);
        Assert.AreEqual(0,await db.ExecuteScalarAsync<int>("SELECT count(*) FROM dbo.MemberPointAccount"),"Task coupons are open to platform members without shop marketing enrollment.");
        await db.ExecuteAsync("UPDATE dbo.ShopCouponClaimRule SET ExpiresOnUtc=now()-interval '1 second'");
        Assert.IsTrue((await Send(HttpMethod.Get,root+"/commerce/tasks/wallet",member)).EnumerateArray()
            .All(row=>row.GetProperty("status").GetString()=="expired"));

        async Task<Guid> Payment()
        {
            var key=Guid.NewGuid();
            await db.ExecuteAsync("""
                INSERT INTO dbo.ShopOrder(ShopOrderKey,PlatformOrderGroupKey,PlatformShopOrderKey,GlobalPersonId,CustomerId,
                    OrderNumber,CurrencyCode,Subtotal,PayableAmount,PaymentStatus)
                VALUES(@key,@key,@key,@member,(SELECT Id FROM dbo.Customer WHERE GlobalPersonId=@member),@number,'CNY',10,10,2)
                """,new {key,member,number=key.ToString("N")});
            await Event("payment",key);
            return key;
        }
        Task Event(string kind,Guid value)=>db.ExecuteAsync("""
            SELECT dbo.shop_task_event(@kind,@key,@member,CURRENT_TIMESTAMP,10)
            """,new {kind,key=value.ToString(),member});
        Task<int> Grants(string code)=>db.ExecuteScalarAsync<int>("""
            SELECT count(*)::int FROM dbo.ShopCouponGrant g JOIN dbo.ShopTask t ON t.Id=g.SourceTaskId WHERE t.Code=@code
            """,new {code});
        async Task Campaign(string code,string kind,decimal threshold,string period,int limit)
        {
            if(code=="DAILY")
                await Send(HttpMethod.Post,root+"/api/tasks/templates",Owner,new {code,name=code,isPercentage=false,discount=2,
                    minimumAmount=0,minimumUnits=1,claimLimit=4,totalLimit=limit,products="",categories="",startsOnUtc=now.AddHours(-1),
                    expiresOnUtc=now.AddHours(1),issuanceEnabled=true,stackable=false});
            else await Send(HttpMethod.Post,root+"/api/shop/pos/coupons/campaigns",Owner,
                new PosCouponCampaign(code,code,false,2,1,[],[],0,1,4,now.AddHours(-1),now.AddHours(1)) {TotalLimit=limit},code);
            await Send(HttpMethod.Post,root+"/api/tasks",Owner,new {code,name=code,kind,threshold,period,couponCode=code,enabled=true});
        }
        async Task<JsonElement> Send(HttpMethod method,string path,Guid actor,object? body=null,string? key=null)
        {
            using var response=await SendAsync(client,method,path,actor,body,key);
            Assert.AreEqual(HttpStatusCode.OK,response.StatusCode, await response.Content.ReadAsStringAsync(Ct));
            return await response.Content.ReadFromJsonAsync<JsonElement>(Ct);
        }
    });
}
