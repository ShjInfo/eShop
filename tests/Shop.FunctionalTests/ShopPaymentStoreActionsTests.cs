using System.Net;
using System.Net.Http.Json;
using Dapper;
using eShop.Shop.API;
using Microsoft.AspNetCore.TestHost;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Npgsql;

namespace Shop.FunctionalTests;

public sealed partial class ShopOperationsRouteTests
{
    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public Task PaymentStoreHistoryAndTermsStayInCustomerShopScope(bool hosted)=>WithShopsAsync(async fixture=>
    {
        await using var platform=hosted?await OpenHostedAsync(fixture):null;
        using var local=hosted?null:OpenDirect("ShopHost.Runtime",fixture.FirstShop);
        using var client=hosted?platform!.GetTestClient():local!.CreateClient();
        var root=hosted?"/api/pos-orders/1":"/api/shop/pos-customer";
        var pos=(hosted?"/api/hosted-shops/1":"")+"/api/shop/pos";
        var person=Guid.NewGuid();var other=Guid.NewGuid();
        await using var db=new NpgsqlConnection(fixture.FirstShop);await db.OpenAsync(Ct);
        var product=await db.ExecuteScalarAsync<long>("INSERT INTO dbo.Product(Name,Price,TrackInventory) VALUES('History fixture product',10,false) RETURNING Id");
        var own=await Seed(person,"Owned-1",2);await Seed(person,"Owned-2",2);
        await Seed(other,"Other customer",2);await Seed(person,"Unpaid",0);
        var first=await Read<CustomerConsumptionPage>(root+"/consumption-history?page=0&size=1",person);
        Assert.AreEqual(1,first.ShopId);Assert.AreEqual(2L,first.Total);Assert.HasCount(1,first.Orders);
        Assert.HasCount(1,first.Orders[0].Items);Assert.AreEqual("History fixture product",first.Orders[0].Items[0].Name);
        var second=await Read<CustomerConsumptionPage>(root+"/consumption-history?page=1&size=1",person);
        Assert.AreNotEqual(first.Orders[0].Id,second.Orders[0].Id);
        Assert.IsTrue(new[]{first.Orders[0].Id,second.Orders[0].Id}.Contains(own));
        Assert.AreEqual(1L,(await Read<CustomerConsumptionPage>(root+"/consumption-history",other)).Total);
        Assert.AreEqual(0L,(await Read<CustomerConsumptionPage>(root+"/consumption-history",Guid.NewGuid())).Total);
        await ExpectAsync(client,HttpMethod.Get,root+"/consumption-history?page=-1",person,HttpStatusCode.BadRequest);
        if(hosted)Assert.AreEqual(0L,(await Read<CustomerConsumptionPage>("/api/pos-orders/2/consumption-history",person)).Total);
        var inactive=await Read<ShopMemberConsumptionPlan>(root+"/member-plan",person);
        Assert.IsFalse(inactive.Enabled);Assert.AreEqual("",inactive.ConsumptionTerms);
        var input=new ShopMemberConsumptionPlanWrite(true,"Fixture member plan","消费条款示例，仅用于隔离测试。",0);
        await ExpectAsync(client,HttpMethod.Put,pos+"/member-plan",Viewer,HttpStatusCode.Forbidden,input);
        var saved=await Write(input);Assert.AreEqual(1L,saved.Version);
        Assert.AreEqual(input.ConsumptionTerms,(await Read<ShopMemberConsumptionPlan>(root+"/member-plan",person)).ConsumptionTerms);
        if(hosted)Assert.IsFalse((await Read<ShopMemberConsumptionPlan>("/api/pos-orders/2/member-plan",person)).Enabled);
        await Write(input with{Enabled=false,ExpectedVersion=1});
        var hidden=await Read<ShopMemberConsumptionPlan>(root+"/member-plan",person);
        Assert.IsFalse(hidden.Enabled);Assert.AreEqual("",hidden.Name);Assert.AreEqual("",hidden.ConsumptionTerms);
        await ExpectAsync(client,HttpMethod.Put,pos+"/member-plan",Owner,HttpStatusCode.Conflict,input);
        Assert.AreEqual(0,await db.ExecuteScalarAsync<int>("SELECT count(*) FROM dbo.MemberPointAccount"));
        Assert.AreEqual(0,await db.ExecuteScalarAsync<int>("SELECT count(*) FROM dbo.PosPayment"));
        Assert.AreEqual(2,await db.ExecuteScalarAsync<int>("SELECT count(*) FROM dbo.DocumentAudit WHERE EntityType='ShopMemberConsumptionPlan'"));

        async Task<long> Seed(Guid customer,string number,int payment)
        {
            await db.ExecuteAsync("INSERT INTO dbo.Customer(GlobalPersonId) VALUES(@customer) ON CONFLICT(GlobalPersonId) DO NOTHING",new{customer});
            var id=await db.ExecuteScalarAsync<long>("""
                INSERT INTO dbo.ShopOrder(ShopOrderKey,PlatformOrderGroupKey,PlatformShopOrderKey,OrderNumber,CurrencyCode,Subtotal,PayableAmount,GlobalPersonId,CustomerId,PaymentStatus)
                VALUES(gen_random_uuid(),gen_random_uuid(),gen_random_uuid(),@number,'CNY',10,10,@customer,(SELECT Id FROM dbo.Customer WHERE GlobalPersonId=@customer),@payment) RETURNING Id
                """,new{number,customer,payment});
            await db.ExecuteAsync("""
                INSERT INTO dbo.ShopOrderItem(ShopOrderId,ProductId,ProductKey,ProductName,UnitPrice,Quantity,TaxAmount,LineTotal,TrackInventorySnapshot,DiscountAmount)
                SELECT @id,Id,ProductKey,Name,10,1,0,10,false,0 FROM dbo.Product WHERE Id=@product
                """,new{id,product});return id;
        }
        async Task<T> Read<T>(string url,Guid actor)
        {
            using var response=await SendAsync(client,HttpMethod.Get,url,actor);
            Assert.AreEqual(HttpStatusCode.OK,response.StatusCode,await response.Content.ReadAsStringAsync(Ct));
            return (await response.Content.ReadFromJsonAsync<T>(Ct))!;
        }
        async Task<ShopMemberConsumptionPlan> Write(ShopMemberConsumptionPlanWrite body)
        {
            using var response=await SendAsync(client,HttpMethod.Put,pos+"/member-plan",Owner,body);
            Assert.AreEqual(HttpStatusCode.OK,response.StatusCode,await response.Content.ReadAsStringAsync(Ct));
            return (await response.Content.ReadFromJsonAsync<ShopMemberConsumptionPlan>(Ct))!;
        }
    });
}
