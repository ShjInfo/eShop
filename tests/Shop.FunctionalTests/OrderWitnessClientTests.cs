using System.Net;
using System.Text.Json;
using Dapper;
using Microsoft.Extensions.Configuration;
using Npgsql;

namespace Shop.FunctionalTests;

public sealed partial class ShopOperationsRouteTests
{
    [TestMethod]
    public Task OrderWitnessBindsRentalAndRepairAcrossThreeClients()
    {
        if(Environment.GetEnvironmentVariable("ESHOP_TEST_ORDER_WITNESS")!="1")
            Assert.Inconclusive("Enable the isolated order witness acceptance fixture.");
        return VerifyTradeAsync("S04",0,orderWitness:true);
    }

    private async Task VerifyOrderWitnessClientsAsync(HttpClient api,string platformConnection,NpgsqlConnection db,
        Uri gateway,Dictionary<string,RepairBrowserActor> actors,IConfiguration settings)
    {
        settings["LocalCommerce:RepairOrderWitnessEnabled"]="true";
        var ledger=Environment.GetEnvironmentVariable("ESHOP_TEST_RENTAL_LEDGER")=="1";
        var repairAccounting=Environment.GetEnvironmentVariable("ESHOP_TEST_REPAIR_ACCOUNTING")=="1";
        var deviceTest=ledger||!repairAccounting&&Environment.GetEnvironmentVariable("ESHOP_ORDER_WITNESS_REAL_DEVICES")=="1";
        var contact=Guid.NewGuid();
        var buyer=actors["customer"].Person;
        await using(var platform=new NpgsqlConnection(platformConnection))
        {
            await platform.ExecuteAsync(ReadResource("PlatformAdmin.API","PlatformAdmin.API.Chat.Schema.sql"));
            await platform.ExecuteAsync("""
                INSERT INTO dbo.PlatformContactRequest
                    (Id,Sender,Recipient,SenderPerson,RecipientPerson,SenderName,RecipientName,State)
                VALUES(@contact,@buyer::text,@owner::text,@buyer,@owner,'客户','商家','Accepted');
                """,new{contact,buyer,owner=Owner});
            if(!deviceTest)
                await platform.ExecuteAsync("""
                    INSERT INTO dbo.PlatformContactOlmDevice(ContactId,Incoming,DeviceId,DeviceKeys,Verified)
                    VALUES(@contact,false,'ORDER_BUYER','{}',true),(@contact,true,'ORDER_MERCHANT','{}',true);
                    """,new{contact});
        }
        var inputs=new Dictionary<string,string>
        {
            ["REPAIR_FIXTURE_RENTAL"]="1",["REPAIR_FIXTURE_ORDER_WITNESS"]="1",
            ["OW_CONTACT"]=contact.ToString("D"),["OW_PLATFORM"]=api.BaseAddress!.AbsoluteUri,
            ["OW_GATEWAY"]=gateway.AbsoluteUri,["OW_CUSTOMER_TOKEN"]=actors["customer"].Token,
            ["OW_CUSTOMER_PERSON"]=buyer.ToString("D"),
            ["OW_MERCHANT_TOKEN"]=actors["merchant"].Token,["OW_MERCHANT_PERSON"]=actors["merchant"].Person.ToString("D"),
            ["OW_OTHER_TOKEN"]=actors["other"].Token,["OW_REVIEWER_TOKEN"]=actors["reviewer"].Token
        };
        if(repairAccounting)
        {
            settings["LocalCommerce:RepairMockAccountingEnabled"]="true";
            inputs.Remove("REPAIR_FIXTURE_RENTAL");
            inputs["ESHOP_ORDER_WITNESS_REAL_DEVICES"]="0";
            foreach(var name in new[]{"NORMAL","DISPUTED"})
            {
                var quote=Guid.NewGuid();
                using var response=await SendAsync(api,HttpMethod.Post,"/api/hosted-shops/1/api/repair/quotes",Owner,new
                {
                    quoteId=quote,buyer,address="隔离空调验收地址",workScope="排水异常上门检修与试机",visitFee=60m,laborRate=2m,
                    laborMinutes=30,partName="排水管",partPrice=80m,partCount=1
                });
                Assert.AreEqual(HttpStatusCode.OK,response.StatusCode,await response.Content.ReadAsStringAsync(Ct));
                inputs["OW_QUOTE_"+name]=quote.ToString("D");
            }
            var accountingArtifacts=await RunCommerceBrowserAsync(api,actors,"order-witness-live.cjs",inputs);
            var count=await db.ExecuteScalarAsync<int>("SELECT count(*)::int FROM dbo.Voucher WHERE Status=1 AND SourceType='RepairReceipt'");
            Assert.AreEqual(4,count);
            Assert.AreEqual(4,await db.ExecuteScalarAsync<int>("SELECT count(*)::int FROM dbo.FundTransaction WHERE SourceType='RepairReceipt'"));
            Assert.AreEqual(1,await db.ExecuteScalarAsync<int>("SELECT count(*)::int FROM dbo.FundTransaction WHERE SourceType='Refund'"));
            foreach(var (name,refund) in new[]{("normal",0m),("disputed",80m)})
            {
                using var receipt=JsonDocument.Parse(await File.ReadAllTextAsync(Path.Combine(accountingArtifacts,"S04","web",name,"receipt.json"),Ct));
                var root=receipt.RootElement;
                Assert.AreEqual(0m,await db.ExecuteScalarAsync<decimal>("SELECT RefundedAmount FROM dbo.ShopOrder WHERE ShopOrderKey=@main",
                    new{main=root.GetProperty("main").GetGuid()}));
                Assert.AreEqual(refund,await db.ExecuteScalarAsync<decimal>("SELECT RefundedAmount FROM dbo.ShopOrder WHERE ShopOrderKey=@extra",
                    new{extra=root.GetProperty("extra").GetGuid()}));
            }
            return;
        }
        if(ledger)
        {
            inputs["REPAIR_FIXTURE_RENTAL_GATEWAY"]=FreeLoopbackUri().AbsoluteUri;
            inputs["REPAIR_FIXTURE_RENTAL_KEY"]=Guid.NewGuid().ToString("N");
            inputs["ESHOP_ORDER_WITNESS_REAL_DEVICES"]="1";
            var accounting=Environment.GetEnvironmentVariable("ESHOP_TEST_RENTAL_ACCOUNTING")=="1";
            if(accounting)
            {
                var repo=Environment.GetEnvironmentVariable("ESHOP_TEST_REPAIR_REPO")!;
                foreach(var script in new[]{"rental-sandbox.sql","rental-ledger.sql"})
                    await db.ExecuteAsync(new CommandDefinition(await File.ReadAllTextAsync(Path.Combine(repo,"docs","database",script),Ct),
                        cancellationToken:Ct));
                inputs["REPAIR_FIXTURE_RENTAL_DB"]=db.ConnectionString;
                inputs["REPAIR_FIXTURE_RENTAL_ACCOUNTING"]="1";
            }
            var ledgerArtifacts=await RunCommerceBrowserAsync(api,actors,"order-witness-live.cjs",inputs);
            foreach(var (name,cents) in new[]{("normal",50000),("disputed",35000)})
            {
                using var receipt=JsonDocument.Parse(await File.ReadAllTextAsync(Path.Combine(ledgerArtifacts,"S25","web",name,"receipt.json"),Ct));
                Assert.AreEqual(cents,receipt.RootElement.GetProperty("sandboxRefund").GetProperty("amountCents").GetInt32());
            }
            return;
        }
        var clients=(Environment.GetEnvironmentVariable("ESHOP_ORDER_WITNESS_CLIENTS")??"web,windows,android").Split(',');
        if(deviceTest)
        {
            Assert.HasCount(1,clients,"Each paired-device run needs its own contact and client profile.");
            inputs["ESHOP_ORDER_WITNESS_REAL_DEVICES"]="1";
        }
        foreach(var client in clients)
        {
            var quoteId=Guid.NewGuid();
            using var proposed=await SendAsync(api,HttpMethod.Post,"/api/hosted-shops/1/api/repair/quotes",Owner,new
            {
                quoteId,buyer,address="隔离空调测试地址",workScope="排水异常上门检修与试机",visitFee=60m,laborRate=2m,
                laborMinutes=30,partName="排水管",partPrice=80m,partCount=1
            });
            Assert.AreEqual(HttpStatusCode.OK,proposed.StatusCode,await proposed.Content.ReadAsStringAsync(Ct));
            inputs["OW_QUOTE_"+client.ToUpperInvariant()]=quoteId.ToString("D");
        }
        var artifacts=await RunCommerceBrowserAsync(api,actors,"order-witness-live.cjs",inputs);
        foreach(var client in clients)
        {
            using var evidence=JsonDocument.Parse(await File.ReadAllTextAsync(Path.Combine(artifacts,"S04",client,"receipt.json"),Ct));
            var changeOrder=evidence.RootElement.GetProperty("extra").GetGuid();
            Assert.AreEqual(80m,await db.ExecuteScalarAsync<decimal>(
                "SELECT ConfirmedPaidAmount FROM dbo.ShopOrder WHERE ShopOrderKey=@changeOrder AND PaymentStatus=2",new{changeOrder}));
            using var rental=JsonDocument.Parse(await File.ReadAllTextAsync(Path.Combine(artifacts,"S25",client,"receipt.json"),Ct));
            Assert.AreEqual(35000,rental.RootElement.GetProperty("sandboxRefund").GetProperty("amountCents").GetInt32());
        }
    }
}
