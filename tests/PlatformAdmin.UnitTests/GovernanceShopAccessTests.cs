using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Dapper;
using Microsoft.AspNetCore.TestHost;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Npgsql;

namespace PlatformAdmin.UnitTests;

public sealed partial class ShopApplicationTests
{
    private static async Task<(string Subject,int Shop)> GovernanceOwnerAsync()
    {
        var subject="governance-"+Guid.NewGuid().ToString("N");
        var application=await Repository.SubmitApplicationAsync(subject,Submit(),CancellationToken.None);
        var approved=await Repository.ReviewApplicationAsync(application.Id,Guid.NewGuid(),new(Shop(await OwnerAsync()),"通过"),true,CancellationToken.None);
        return(subject,approved.ShopId!.Value);
    }
    private static void GovernanceIdentity(HttpClient client,string role,string subject)
    {
        client.DefaultRequestHeaders.Remove("X-Test-User");client.DefaultRequestHeaders.Remove("X-Test-Subject");
        client.DefaultRequestHeaders.Add("X-Test-User",role);client.DefaultRequestHeaders.Add("X-Test-Subject",subject);
    }
    [TestMethod]
    public async Task GovernanceReadersRequireVerifiedMerchantOrExplicitLedgerRole()
    {
        var owner=await GovernanceOwnerAsync();
        await using var app=await TestAppAsync(governance:true);using var client=app.GetTestClient();
        var ledger="/api/governance/ledger?month=2099-01";
        var export="/api/governance/ledger/export?month=2099-01&format=csv";
        using(var anonymous=await client.GetAsync(ledger))Assert.AreEqual(HttpStatusCode.Unauthorized,anonymous.StatusCode);
        foreach(var role in new[]{"guest","registered","shop-owner"})
        {
            GovernanceIdentity(client,role,"not-a-merchant");
            foreach(var url in new[]{ledger,export,"/api/group-buying/public/ledger?clusterId=1&month=2099-01","/api/governance/committee/proposals","/api/governance/committee/proposals/1"})
            {using var denied=await client.GetAsync(url);Assert.IsTrue(denied.StatusCode is HttpStatusCode.Forbidden or HttpStatusCode.Unauthorized,$"{role}: {url}");}
        }
        foreach(var role in new[]{"investor","ledger-reader","shop-platform-admin","system-admin"})
        {
            GovernanceIdentity(client,role,"authorized-reader");
            foreach(var url in new[]{ledger,export})
            {using var permitted=await client.GetAsync(url);Assert.AreEqual(HttpStatusCode.NotFound,permitted.StatusCode,role);}
            using(var group=await client.GetAsync("/api/group-buying/public/ledger?clusterId=1&month=2099-01"))Assert.AreEqual(HttpStatusCode.OK,group.StatusCode);
            if(role is "investor" or "ledger-reader")
            {
                using var committee=await client.GetAsync("/api/governance/committee/proposals");Assert.AreEqual(HttpStatusCode.Forbidden,committee.StatusCode);
                using var create=await client.PostAsJsonAsync("/api/governance/committee/proposals",new{title="不可发起",body="正文",category="rule",shopId=owner.Shop});Assert.AreEqual(HttpStatusCode.Forbidden,create.StatusCode);
            }
        }
        GovernanceIdentity(client,"shop-owner",owner.Subject);
        using(var permitted=await client.GetAsync(ledger))Assert.AreEqual(HttpStatusCode.NotFound,permitted.StatusCode);
        using(var permitted=await client.GetAsync("/api/governance/committee/proposals"))Assert.AreEqual(HttpStatusCode.OK,permitted.StatusCode);
        using(var noMembership=await client.PostAsJsonAsync("/api/governance/committee/proposals",new{title="无委员资格",body="正文",category="rule",shopId=owner.Shop}))Assert.AreEqual(HttpStatusCode.Forbidden,noMembership.StatusCode);
        GovernanceIdentity(client,"registered",owner.Subject);
        using(var revokedRole=await client.GetAsync(ledger))Assert.AreEqual(HttpStatusCode.Forbidden,revokedRole.StatusCode);
        GovernanceIdentity(client,"shop-owner",owner.Subject);
        await using var db=new NpgsqlConnection(ConnectionString);
        await db.ExecuteAsync("UPDATE dbo.shop SET isdisabled=true WHERE id=@id",new{id=owner.Shop});
        using(var denied=await client.GetAsync(ledger))Assert.AreEqual(HttpStatusCode.Forbidden,denied.StatusCode);
        GovernanceIdentity(client,"registered",owner.Subject);
        using(var denied=await client.GetAsync(ledger))Assert.AreEqual(HttpStatusCode.Forbidden,denied.StatusCode);
    }

    [TestMethod]
    public async Task ProposalOriginIsValidatedAndSnapshotSurvivesRenameAndMigration()
    {
        var owner=await GovernanceOwnerAsync();var other=await GovernanceOwnerAsync();
        await using var db=new NpgsqlConnection(ConnectionString);
        await db.ExecuteAsync("INSERT INTO committee.member VALUES(@subject,CURRENT_DATE-1,CURRENT_DATE+30)",new{subject=owner.Subject});
        await using var app=await TestAppAsync(governance:true);using var client=app.GetTestClient();
        GovernanceIdentity(client,"shop-owner",owner.Subject);
        var baseUrl="/api/governance/committee/proposals";
        using(var forged=await client.PostAsJsonAsync(baseUrl,new{title="冒用另一店",body="正文",category="rule",shopId=other.Shop,shopName="伪造店名"}))Assert.AreEqual(HttpStatusCode.Forbidden,forged.StatusCode);
        using(var missing=await client.PostAsJsonAsync(baseUrl,new{title="不存在",body="正文",category="rule",shopId=int.MaxValue}))Assert.AreEqual(HttpStatusCode.Forbidden,missing.StatusCode);
        var expectedName=await db.ExecuteScalarAsync<string>("SELECT name FROM dbo.shop WHERE id=@id",new{id=owner.Shop});
        using var created=await client.PostAsJsonAsync(baseUrl,new{title="测试提案",body="正文",category="rule",shopId=owner.Shop,shopName="不能信任客户端名称"});
        Assert.AreEqual(HttpStatusCode.OK,created.StatusCode);
        var id=(await created.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetInt64();
        var row=await db.QuerySingleAsync<(int Shop,string Name,string Author)>("SELECT shop_id,shop_name,author FROM committee.proposal WHERE id=@id",new{id});
        Assert.AreEqual(owner.Shop,row.Shop);Assert.AreEqual(expectedName,row.Name);Assert.AreEqual(owner.Subject,row.Author);
        var audit=await db.QuerySingleAsync<(int Shop,string Name,string Actor)>("SELECT actor_shop_id,actor_shop_name,actor FROM committee.audit WHERE proposal_id=@id AND action='create'",new{id});
        Assert.AreEqual(owner.Shop,audit.Shop);Assert.AreEqual(expectedName,audit.Name);Assert.AreEqual(owner.Subject,audit.Actor);
        await db.ExecuteAsync("UPDATE dbo.shop SET name='重命名后的店铺' WHERE id=@id",new{id=owner.Shop});
        var legacy=await db.ExecuteScalarAsync<long>("INSERT INTO committee.proposal(title,body,category,author) VALUES('历史提案','旧记录','rule',@subject) RETURNING id",new{subject=owner.Subject});
        await eShop.PlatformAdmin.API.PlatformDatabase.InitializeAsync(Configuration,CancellationToken.None);
        Assert.IsFalse(await db.ExecuteScalarAsync<bool>("SELECT shop_id IS NOT NULL OR shop_name IS NOT NULL FROM committee.proposal WHERE id=@id",new{id=legacy}));
        using var details=await client.GetAsync(baseUrl+"/"+id);Assert.AreEqual(HttpStatusCode.OK,details.StatusCode);
        var detail=await details.Content.ReadFromJsonAsync<JsonElement>();
        Assert.AreEqual(owner.Shop,detail.GetProperty("proposal").GetProperty("authorShopId").GetInt32());
        Assert.AreEqual(expectedName,detail.GetProperty("proposal").GetProperty("authorShopName").GetString());
        using var list=await client.GetAsync(baseUrl);var items=await list.Content.ReadFromJsonAsync<JsonElement>();
        Assert.AreEqual(owner.Shop,items.EnumerateArray().Single(x=>x.GetProperty("id").GetInt64()==id).GetProperty("authorShopId").GetInt32());
        GovernanceIdentity(client,"shop-owner",other.Subject);
        using var hiddenDraft=await client.GetAsync(baseUrl+"/"+id);Assert.AreEqual(HttpStatusCode.NotFound,hiddenDraft.StatusCode);
    }

    [TestMethod]
    public async Task AuthorizedLedgerReadersCanReadAndExportButCannotWrite()
    {
        var owner=await GovernanceOwnerAsync();
        await using var db=new NpgsqlConnection(ConnectionString);
        await db.ExecuteAsync("""
            INSERT INTO dbo.platform_pnl_monthly(month_start,revenue,cost,covered_shops,eligible_shops,service_fee_rate,source_reference,published_at)
            VALUES('2001-02-01',1234,234,1,2,0.02,'governance-access-isolated',now())
            """);
        await using var app=await TestAppAsync(governance:true);using var client=app.GetTestClient();
        foreach(var entry in new[]{("shop-owner",owner.Subject),("investor","explicit-investor"),("ledger-reader","explicit-reader"),("shop-platform-admin","platform-admin")})
        {
            GovernanceIdentity(client,entry.Item1,entry.Item2);
            using var read=await client.GetAsync("/api/governance/ledger?month=2001-02");Assert.AreEqual(HttpStatusCode.OK,read.StatusCode);
            var row=await read.Content.ReadFromJsonAsync<JsonElement>();Assert.AreEqual(1000m,row.GetProperty("netIncome").GetDecimal());
            foreach(var format in new[]{"csv","pdf"})
            {
                using var export=await client.GetAsync("/api/governance/ledger/export?month=2001-02&format="+format);
                Assert.AreEqual(HttpStatusCode.OK,export.StatusCode);Assert.IsTrue((await export.Content.ReadAsByteArrayAsync()).Length>0);
            }
            if(entry.Item1 is "investor" or "ledger-reader")
            {
                using var write=await client.PostAsJsonAsync("/api/governance/ledger/publish",new{month="2001-02"});
                Assert.AreEqual(HttpStatusCode.Forbidden,write.StatusCode);
            }
        }
    }

    [TestMethod]
    public async Task MemberActionAuditsKeepShopIdentityWithoutExposingVoterIdentity()
    {
        var a=await GovernanceOwnerAsync();var b=await GovernanceOwnerAsync();
        await using var db=new NpgsqlConnection(ConnectionString);
        await db.ExecuteAsync("INSERT INTO committee.member VALUES(@subject,CURRENT_DATE-1,CURRENT_DATE+30)",new[]{new{subject=a.Subject},new{subject=b.Subject}});
        await using var app=await TestAppAsync(governance:true);using var client=app.GetTestClient();
        const string url="/api/governance/committee/proposals";
        GovernanceIdentity(client,"shop-owner",a.Subject);
        using var created=await client.PostAsJsonAsync(url,new{title="投票审计",body="隔离测试",category="rule",shopId=a.Shop});Assert.AreEqual(HttpStatusCode.OK,created.StatusCode);
        var id=(await created.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetInt64();
        GovernanceIdentity(client,"shop-platform-admin","platform-operator");
        using(var opened=await client.PostAsync($"{url}/{id}/open",null))Assert.AreEqual(HttpStatusCode.OK,opened.StatusCode);
        GovernanceIdentity(client,"shop-owner",b.Subject);
        using(var second=await client.PostAsync($"{url}/{id}/second",null))Assert.AreEqual(HttpStatusCode.OK,second.StatusCode);
        GovernanceIdentity(client,"shop-platform-admin","platform-operator");
        using(var voting=await client.PostAsync($"{url}/{id}/start-voting",null))Assert.AreEqual(HttpStatusCode.OK,voting.StatusCode);
        GovernanceIdentity(client,"investor","read-only-investor");
        using(var denied=await client.PostAsJsonAsync($"{url}/{id}/vote",new{choice="yes"}))Assert.AreEqual(HttpStatusCode.Forbidden,denied.StatusCode);
        GovernanceIdentity(client,"shop-owner",a.Subject);
        using(var vote=await client.PostAsJsonAsync($"{url}/{id}/vote",new{choice="yes"}))Assert.AreEqual(HttpStatusCode.OK,vote.StatusCode);
        Assert.AreEqual(a.Shop,await db.ExecuteScalarAsync<int>("SELECT actor_shop_id FROM committee.audit WHERE proposal_id=@id AND action='vote'",new{id}));
        using var detailResponse=await client.GetAsync($"{url}/{id}");var detail=await detailResponse.Content.ReadFromJsonAsync<JsonElement>();
        var audit=detail.GetProperty("timeline").EnumerateArray().Single(x=>x.GetProperty("action").GetString()=="vote");
        Assert.AreEqual(JsonValueKind.Null,audit.GetProperty("actor").ValueKind);
        Assert.AreEqual(JsonValueKind.Null,audit.GetProperty("actorShopId").ValueKind);
        Assert.AreEqual(JsonValueKind.Null,audit.GetProperty("actorShopName").ValueKind);
        await db.ExecuteAsync("UPDATE dbo.shop SET ownersubject='transferred-owner' WHERE id=@id",new{id=a.Shop});
        using var revoked=await client.PostAsJsonAsync($"{url}/{id}/vote",new{choice="no"});Assert.AreEqual(HttpStatusCode.Forbidden,revoked.StatusCode);
    }
}
