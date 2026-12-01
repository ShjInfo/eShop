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
    public Task PosPhoneCheckoutIsScopedAndNeverPostsPayment(bool hosted)=>WithShopsAsync(async fixture=>
    {
        await using var hostedApp=hosted?await OpenHostedAsync(fixture):null;
        using var localApp=hosted?null:OpenDirect("ShopHost.Runtime",fixture.FirstShop);
        using var client=hosted?hostedApp!.GetTestClient():localApp!.CreateClient();
        var pos=(hosted?"/api/hosted-shops/1":"")+"/api/shop/pos";
        var customer=hosted?"/api/pos-orders/1":"/api/shop/pos-customer";
        var person=Guid.NewGuid();var other=Guid.NewGuid();
        await using var db=new NpgsqlConnection(fixture.FirstShop);await db.OpenAsync(Ct);
        var warehouse=await db.ExecuteScalarAsync<long>("SELECT Id FROM dbo.Warehouse WHERE IsDefault");
        var product=await db.ExecuteScalarAsync<long>("INSERT INTO dbo.Product(Name,Price,TrackInventory) VALUES('Phone checkout fixture',10,false) RETURNING Id");
        var terminal=await Call<PosTerminal>(HttpMethod.Post,pos+"/terminals",Owner,new PosTerminalInput(Guid.NewGuid(),"Phone fixture",warehouse,0));
        var shift=await Call<PosShift>(HttpMethod.Post,pos+"/shifts",Owner,new PosOpenShift(Guid.NewGuid(),terminal.Id,0));
        var beforeFunds=await db.ExecuteScalarAsync<long>("SELECT count(*) FROM dbo.FundTransaction");
        var beforeInventory=await db.ExecuteScalarAsync<long>("SELECT count(*) FROM dbo.InventoryLedger");
        var member=await Call<PosMemberIdentity>(HttpMethod.Post,customer+"/member",person);
        var input=new PosCustomerCheckoutInput(Guid.NewGuid(),shift.Id,member.MemberCode,[new(product,2)],20,Scope:new(1,Owner));
        var quote=await ShopPos.PrepareCustomerCheckoutAsync(db,Owner,true,hosted?"platform":"local",input,Ct);
        Assert.AreEqual(20m,quote.Amount);
        var created=await Call<PosCustomerCheckout>(HttpMethod.Post,pos+"/customer-checkouts",Owner,input);
        Assert.AreEqual(20m,created.Amount);Assert.AreEqual("PendingCustomer",created.State);Assert.IsFalse(created.PaymentAvailable);
        Assert.AreEqual(created.CheckoutKey,(await Call<PosCustomerCheckout>(HttpMethod.Post,pos+"/customer-checkouts",Owner,input)).CheckoutKey);
        await ExpectAsync(client,HttpMethod.Post,pos+"/customer-checkouts",Owner,HttpStatusCode.Conflict,input with{ExpectedAmount=19},"changed");
        await ExpectAsync(client,HttpMethod.Post,pos+"/customer-checkouts",Owner,HttpStatusCode.Conflict,input with{CheckoutKey=Guid.NewGuid(),ExpectedAmount=19},"wrong-price");
        await Assert.ThrowsAsync<PostgresException>(async()=>await db.ExecuteAsync("INSERT INTO dbo.MemberPointAccount(MemberCode) VALUES('UNLINKED-PHONE')"));
        await ExpectAsync(client,HttpMethod.Post,pos+"/members",Owner,HttpStatusCode.BadRequest,new PosMemberInput("UNLINKED-PHONE"),"unlinked");
        // Simulate a historical row; never disable the guard in a live shop.
        await db.ExecuteAsync("ALTER TABLE dbo.MemberPointAccount DISABLE TRIGGER MemberPointAccount_PlatformPrerequisite; INSERT INTO dbo.MemberPointAccount(MemberCode) VALUES('LEGACY-UNLINKED'); ALTER TABLE dbo.MemberPointAccount ENABLE TRIGGER MemberPointAccount_PlatformPrerequisite;");
        await ExpectAsync(client,HttpMethod.Get,pos+"/members/LEGACY-UNLINKED",Owner,HttpStatusCode.NotFound);
        await ExpectAsync(client,HttpMethod.Post,pos+"/customer-checkouts",Owner,HttpStatusCode.Forbidden,input with{CheckoutKey=Guid.NewGuid(),Scope=new(2,Owner)},"scope");
        await ExpectAsync(client,HttpMethod.Post,pos+"/customer-checkouts",Viewer,HttpStatusCode.Forbidden,input,"viewer");
        var mine=await Call<PosCustomerCheckout[]>(HttpMethod.Get,customer+"/checkouts",person);
        Assert.HasCount(1,mine);Assert.IsEmpty(await Call<PosCustomerCheckout[]>(HttpMethod.Get,customer+"/checkouts",other));
        var path=customer+$"/checkouts/{created.CheckoutKey:D}";
        await ExpectAsync(client,HttpMethod.Post,path+"/decision",other,HttpStatusCode.NotFound,new PosCheckoutDecision(true));
        await Call<PosCustomerCheckout>(HttpMethod.Post,path+"/decision",person,new PosCheckoutDecision(true));
        Assert.AreEqual("CustomerConfirmed",(await Call<PosCustomerCheckout>(HttpMethod.Post,path+"/decision",person,new PosCheckoutDecision(true))).State);
        await ExpectAsync(client,HttpMethod.Post,path+"/payment-report",person,HttpStatusCode.Conflict,new PosCheckoutPaymentReport("WeChat",19));
        var reported=await Call<PosCustomerCheckout>(HttpMethod.Post,path+"/payment-report",person,new PosCheckoutPaymentReport("WeChat",20,"fixture-only-no-payment"));
        Assert.AreEqual("CustomerReportedPaid",reported.State);Assert.IsFalse(reported.PaymentAvailable);
        await Call<PosCustomerCheckout>(HttpMethod.Post,path+"/payment-report",person,new PosCheckoutPaymentReport("WeChat",20,"fixture-only-no-payment"));
        await ExpectAsync(client,HttpMethod.Post,path+"/payment-report",other,HttpStatusCode.NotFound,new PosCheckoutPaymentReport("WeChat",20));
        await ExpectAsync(client,HttpMethod.Post,pos+"/customer-checkouts",Owner,HttpStatusCode.Conflict,input with{CheckoutKey=Guid.NewGuid()},"blocked-by-report");
        var staffPath=pos+$"/customer-checkouts/{created.CheckoutKey:D}";
        await ExpectAsync(client,HttpMethod.Get,staffPath,person,HttpStatusCode.Forbidden);
        await ExpectAsync(client,HttpMethod.Post,staffPath+"/receipt-review",Viewer,HttpStatusCode.Forbidden,new PosCheckoutReceiptReview("Received","fixture"));
        var reviewed=await Call<PosCustomerCheckout>(HttpMethod.Post,staffPath+"/receipt-review",Owner,new PosCheckoutReceiptReview("Received","isolated fixture, no actual payment"));
        Assert.AreEqual("Received",reviewed.ReceiptReview);Assert.AreEqual("CustomerReportedPaid",reviewed.State);
        await Call<PosCustomerCheckout>(HttpMethod.Post,staffPath+"/cancel",Owner,new PosCheckoutDecision(false));
        await ExpectAsync(client,HttpMethod.Post,path+"/decision",person,HttpStatusCode.Conflict,new PosCheckoutDecision(true));
        await Call<PosCouponInfo>(HttpMethod.Post,pos+"/coupons",Owner,new PosCouponInput("PHONE-COUPON",4,DateTimeOffset.UtcNow.AddDays(1)));
        var discounted=input with{CheckoutKey=Guid.NewGuid(),CouponCode="PHONE-COUPON",ExpectedAmount=16};
        var discountPreview=await Call<PosCustomerCheckout>(HttpMethod.Post,pos+"/customer-checkouts",Owner,discounted);
        Assert.AreEqual(20m,discountPreview.Subtotal);Assert.AreEqual(4m,discountPreview.Discount);Assert.AreEqual(16m,discountPreview.Amount);
        Assert.AreEqual(0,await db.ExecuteScalarAsync<int>("SELECT count(*) FROM dbo.CouponRedemption"));
        await Call<PosCustomerCheckout>(HttpMethod.Post,pos+$"/customer-checkouts/{discounted.CheckoutKey:D}/cancel",Owner,new PosCheckoutDecision(false));
        var expired=input with{CheckoutKey=Guid.NewGuid()};
        await Call<PosCustomerCheckout>(HttpMethod.Post,pos+"/customer-checkouts",Owner,expired);
        await db.ExecuteAsync("UPDATE dbo.PosCustomerCheckout SET CreatedOnUtc=(now() AT TIME ZONE 'UTC')-interval '20 minutes',ExpiresOnUtc=(now() AT TIME ZONE 'UTC')-interval '10 minutes' WHERE CheckoutKey=@CheckoutKey",expired);
        await ExpectAsync(client,HttpMethod.Post,customer+$"/checkouts/{expired.CheckoutKey:D}/decision",person,HttpStatusCode.Conflict,new PosCheckoutDecision(true));
        Assert.AreEqual(0,await db.ExecuteScalarAsync<int>("SELECT count(*) FROM dbo.ShopOrder"));
        Assert.AreEqual(0,await db.ExecuteScalarAsync<int>("SELECT count(*) FROM dbo.PosPayment"));
        Assert.AreEqual(0,await db.ExecuteScalarAsync<int>("SELECT count(*) FROM dbo.MemberPointTransaction"));
        Assert.AreEqual(beforeFunds,await db.ExecuteScalarAsync<long>("SELECT count(*) FROM dbo.FundTransaction"));
        Assert.AreEqual(beforeInventory,await db.ExecuteScalarAsync<long>("SELECT count(*) FROM dbo.InventoryLedger"));
        var memberships=await db.ExecuteScalarAsync<int>("SELECT count(*) FROM dbo.MemberPointAccount");
        var platformCode="P-"+Guid.NewGuid().ToString("N").ToUpperInvariant();
        var platformInput=input with{CheckoutKey=Guid.NewGuid(),MemberCode=platformCode};
        var platformPreview=await ShopPos.PrepareCustomerCheckoutAsync(db,Owner,true,hosted?"platform":"local",platformInput,Ct,
            (code,_)=>Task.FromResult<Guid?>(code==platformCode?other:null));
        Assert.AreEqual(20m,platformPreview.Amount);
        Assert.IsTrue(await db.ExecuteScalarAsync<bool>("SELECT MemberId IS NULL AND PersonId=@other FROM dbo.PosCustomerCheckout WHERE CheckoutKey=@CheckoutKey",new{other,platformInput.CheckoutKey}));
        Assert.AreEqual(memberships,await db.ExecuteScalarAsync<int>("SELECT count(*) FROM dbo.MemberPointAccount"));
        await ShopPos.DecideCustomerCheckoutAsync(db,platformPreview.CheckoutKey,other,true,Ct);
        Assert.AreEqual(0,await db.ExecuteScalarAsync<int>("SELECT count(*) FROM dbo.ShopOrder"));
        await ShopPos.CancelCustomerCheckoutAsync(db,platformPreview.CheckoutKey,Owner,true,hosted?"platform":"local",Ct);

        async Task<T> Call<T>(HttpMethod method,string url,Guid actor,object? body=null)
        {
            using var response=await SendAsync(client,method,url,actor,body,Guid.NewGuid().ToString("N"));
            Assert.AreEqual(HttpStatusCode.OK,response.StatusCode,await response.Content.ReadAsStringAsync(Ct));
            return (await response.Content.ReadFromJsonAsync<T>(Ct))!;
        }
    });
}
