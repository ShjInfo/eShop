using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Dapper;
using eShop.Shop.API;
using Microsoft.AspNetCore.TestHost;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Npgsql;

namespace Shop.FunctionalTests;

public sealed partial class ShopOperationsRouteTests
{
    [TestMethod]
    public Task ElectronicReceiptTokenInvoiceAndRateLimit() => WithShopsAsync(async fixture =>
    {
        await using var host=await OpenHostedAsync(fixture);
        using var client=host.GetTestClient();
        await using var db=new NpgsqlConnection(fixture.FirstShop);
        var (product,warehouse)=await SeedRealTimeProductAsync(db,3);
        await db.ExecuteAsync("UPDATE dbo.ShopInstance SET PosReceiptAddress='测试店铺地址'");
        const string shop="/api/hosted-shops/1";
        const string pos=shop+"/api/shop/pos";
        const string web=shop+"/r";
        var terminal=await Staff<PosTerminal>(pos+"/terminals",new PosTerminalInput(Guid.NewGuid(),"F8 终端",warehouse),"terminal");
        var shift=await Staff<PosShift>(pos+"/shifts",new PosOpenShift(Guid.NewGuid(),terminal.Id,0),"shift");
        var sale=new PosSaleInput(Guid.NewGuid(),shift.Id,[new(product,1)],new("Manual","Cash",20));
        var receipt=await Staff<PosReceipt>(pos+"/sales",sale,sale.SaleKey.ToString("N"));
        Assert.AreEqual(64,receipt.ElectronicToken?.Length);
        Assert.AreNotEqual(receipt.ClaimCode,receipt.ElectronicToken);
        Assert.AreEqual(receipt.ElectronicToken,(await Staff<PosReceipt>(pos+"/sales",sale,sale.SaleKey.ToString("N"))).ElectronicToken);
        using var html=await client.GetAsync(web,Ct);
        Assert.AreEqual(HttpStatusCode.OK,html.StatusCode);
        Assert.IsTrue(html.Headers.CacheControl?.NoStore ?? false);
        Assert.Contains("申请发票",await html.Content.ReadAsStringAsync(Ct));
        using var read=await client.PostAsJsonAsync(web+"/read",new {token=receipt.ElectronicToken},Ct);
        Assert.AreEqual(HttpStatusCode.OK,read.StatusCode,await read.Content.ReadAsStringAsync(Ct));
        Assert.IsTrue(read.Headers.CacheControl?.NoStore ?? false);
        var document=await read.Content.ReadFromJsonAsync<JsonElement>(Ct);
        Assert.AreEqual(receipt.ReceiptNumber,document.GetProperty("receiptNumber").GetString());
        Assert.AreEqual(receipt.ShopName,document.GetProperty("shopName").GetString());
        Assert.AreEqual(receipt.ShopAddress,document.GetProperty("shopAddress").GetString());
        Assert.AreEqual(receipt.Received,document.GetProperty("received").GetDecimal());
        Assert.AreEqual(receipt.Amount,document.GetProperty("amount").GetDecimal());
        Assert.AreEqual(receipt.ShiftId,document.GetProperty("shiftId").GetInt64());
        Assert.AreEqual(receipt.Cashier.ToString("N")[..8],document.GetProperty("cashier").GetString());
        Assert.AreEqual(receipt.Lines.Single().ProductName,document.GetProperty("lines")[0].GetProperty("productName").GetString());
        Assert.IsFalse(document.TryGetProperty("electronicToken",out _));
        Assert.IsFalse(document.TryGetProperty("memberCode",out _));

        var request=new {token=receipt.ElectronicToken,title="测试抬头",taxNumber="911100001234567890",email="fixture@example.test"};
        using var denied=await client.PostAsJsonAsync("/api/hosted-shops/2/r/invoice",request,Ct);
        Assert.AreEqual(HttpStatusCode.NotFound,denied.StatusCode);
        using var invoice=await client.PostAsJsonAsync(web+"/invoice",request,Ct);
        Assert.AreEqual(HttpStatusCode.OK,invoice.StatusCode,await invoice.Content.ReadAsStringAsync(Ct));
        using var duplicate=await client.PostAsJsonAsync(web+"/invoice",request,Ct);
        Assert.AreEqual(HttpStatusCode.Conflict,duplicate.StatusCode);
        Assert.AreEqual(1,await db.ExecuteScalarAsync<int>("SELECT count(*) FROM dbo.PosInvoiceRequest WHERE Status='Pending' AND Email='fixture@example.test' AND Amount=10"));
        var statusPath=pos+$"/sales/{receipt.OrderId}/invoice-request/status";
        using var noStatus=await SendAsync(client,HttpMethod.Put,statusPath,Guid.NewGuid(),new {status="Issued"});
        Assert.AreEqual(HttpStatusCode.Forbidden,noStatus.StatusCode);
        using var issued=await SendAsync(client,HttpMethod.Put,statusPath,Owner,new {status="Issued"});
        Assert.AreEqual(HttpStatusCode.OK,issued.StatusCode,await issued.Content.ReadAsStringAsync(Ct));
        Assert.AreEqual("Issued",await db.ExecuteScalarAsync<string>("SELECT Status FROM dbo.PosInvoiceRequest"));
        using var noRevoke=await SendAsync(client,HttpMethod.Post,pos+$"/sales/{receipt.OrderId}/electronic-receipt/revoke",Guid.NewGuid(),null);
        Assert.AreEqual(HttpStatusCode.Forbidden,noRevoke.StatusCode);
        await db.ExecuteAsync("UPDATE dbo.PosElectronicReceipt SET ExpiresOnUtc=now()-interval '1 second' WHERE OrderId=@OrderId",receipt);
        using var expired=await client.PostAsJsonAsync(web+"/read",new {token=receipt.ElectronicToken},Ct);
        Assert.AreEqual(HttpStatusCode.NotFound,expired.StatusCode);
        var nextSale=sale with {SaleKey=Guid.NewGuid()};
        var nextReceipt=await Staff<PosReceipt>(pos+"/sales",nextSale,nextSale.SaleKey.ToString("N"));
        Assert.AreNotEqual(receipt.ElectronicToken,nextReceipt.ElectronicToken);
        using var revoked=await SendAsync(client,HttpMethod.Post,pos+$"/sales/{nextReceipt.OrderId}/electronic-receipt/revoke",Owner,null);
        Assert.AreEqual(HttpStatusCode.NoContent,revoked.StatusCode);
        using var revokedRead=await client.PostAsJsonAsync(web+"/read",new {token=nextReceipt.ElectronicToken},Ct);
        Assert.AreEqual(HttpStatusCode.NotFound,revokedRead.StatusCode);
        var blocked=false;
        for(var attempt=0;attempt<31&&!blocked;attempt++)
        {
            using var guess=await client.PostAsJsonAsync(web+"/read",new {token=new string('0',64)},Ct);
            blocked=guess.StatusCode==HttpStatusCode.TooManyRequests;
            if(!blocked)Assert.AreEqual(HttpStatusCode.NotFound,guess.StatusCode);
        }
        Assert.IsTrue(blocked);

        async Task<T> Staff<T>(string path,object input,string key)
        {
            using var response=await SendAsync(client,HttpMethod.Post,path,Owner,input,key);
            Assert.AreEqual(HttpStatusCode.OK,response.StatusCode,await response.Content.ReadAsStringAsync(Ct));
            return (await response.Content.ReadFromJsonAsync<T>(Ct))!;
        }
    });
}
