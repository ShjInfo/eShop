using System.Security.Claims;
using Dapper;
using eShop.Community;
using eShop.PlatformAdmin.API;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;

namespace PlatformAdmin.UnitTests;

public sealed partial class ShopApplicationTests
{
    [TestMethod]
    public async Task CommunityCaptainDatabaseScopeConsensusFilingExecutionAndRevocation()
    {
        var ct = CancellationToken.None;
        var admin = await OwnerAsync(); var a = await OwnerAsync(); var b = await OwnerAsync(); var c = await OwnerAsync();
        await using var db = new NpgsqlConnection(ConnectionString);
        await db.ExecuteAsync("""
            INSERT INTO dbo.personroles(person_id,customerrole_id)
            SELECT p.id,r.id FROM dbo.person p CROSS JOIN dbo.customerrole r
            WHERE p.personguid=@admin AND r.systemname='PlatformAdministrators' ON CONFLICT DO NOTHING
            """, new { admin });
        var service = new CommunityCaptainService(Configuration, new CommunityUnusedHttpClients());
        ClaimsPrincipal User(Guid id) => new(new ClaimsIdentity(new[] { new Claim("global_person_id", id.ToString()), new Claim(ClaimTypes.Role, "Registered") }.Concat(id==admin?[new Claim(ClaimTypes.Role,"PlatformAdministrators")]:Array.Empty<Claim>()), "test"));
        await Assert.ThrowsExactlyAsync<ShopRegistrationException>(()=>service.Create(User(a),new(){Name="越权建立小区",Text="团长不能自行设立"},ct));
        async Task<CommunityDistrict> District(Guid id) => (await service.Read(User(admin), ct)).Districts.Single(d => d.Id == id);
        async Task Send(Guid id, Guid actor, CommunityCommand input)
        {
            var current = await District(id);
            await service.Command(User(actor), id, input with { Version = current.Version }, ct);
        }
        async Task<CommunityDistrict> Create(string name, Guid captain)
        {
            var d = await service.Create(User(admin), new() { Name = name, Text = "隔离测试管理小区" }, ct);
            await Send(d.Id, admin, new() { Action = "appoint", PersonId = captain, Text = "管理员正式指定" });
            return await District(d.Id);
        }
        var first = await Create("社区甲", a);
        var called=false;
        var incompatible=await Assert.ThrowsExactlyAsync<ShopRegistrationException>(()=>service.ChangeIdentityRoles(User(admin),a,true,()=>{called=true;return Task.FromResult<Microsoft.AspNetCore.Http.IResult>(Microsoft.AspNetCore.Http.Results.Ok());},ct));
        Assert.AreEqual(409,incompatible.StatusCode);Assert.IsFalse(called);
        var editorBody=System.Text.Json.JsonSerializer.Serialize(new{personGuid=a,username="test-captain",roles=new[]{"Registered","ShopAdministrator"},options=new[]{"Registered","ShopAdministrator","PlatformAdministrators"}});
        await service.ChangeIdentityRoles(User(admin),a,false,()=>Task.FromResult<Microsoft.AspNetCore.Http.IResult>(Microsoft.AspNetCore.Http.Results.Content(editorBody,"application/json",statusCode:200)),ct);
        Assert.AreEqual(3,await db.ExecuteScalarAsync<int>("SELECT count(*) FROM dbo.personroles pr JOIN dbo.person p ON p.id=pr.person_id JOIN dbo.customerrole r ON r.id=pr.customerrole_id WHERE p.personguid=@a AND r.systemname IN ('Registered','ShopAdministrator','CommunityCaptains')",new{a}));
        Assert.IsTrue((await service.Access(User(a),ct)).Captain);
        Assert.IsFalse((await service.Access(User(a),ct)).Admin);
        Assert.IsTrue((await service.ActiveCaptains(User(admin),ct)).Contains(a));
        await Assert.ThrowsExactlyAsync<ShopRegistrationException>(()=>service.ActiveCaptains(User(a),ct));
        var role=await service.Role(User(admin),ct);Assert.AreEqual("小区团长",role.Name);Assert.AreEqual(1,role.MemberCount);
        using(var identityClient=new HttpClient(new CommunityRoleCatalogHandler()))
        using(var services=new ServiceCollection().AddSingleton(service).BuildServiceProvider())
        {
            var context=new DefaultHttpContext{User=User(admin),RequestServices=services};
            context.Request.Headers.Authorization="Bearer role-fixture";
            var forwarding=new ConfigurationBuilder().AddConfiguration(Configuration).AddInMemoryCollection(
                new Dictionary<string,string?>{["Identity:Url"]="https://identity.test"}).Build();
            var response=await IdentityCustomerDirectory.GetCustomerRolesAsync(context,new CommunityRoleHttpClients(identityClient),forwarding,ct);
            var body=(Microsoft.AspNetCore.Http.HttpResults.ContentHttpResult)response;
            Assert.AreEqual(200,body.StatusCode);
            using var rows=System.Text.Json.JsonDocument.Parse(body.ResponseContent!);
            Assert.AreEqual(2,rows.RootElement.GetArrayLength());
            var names=rows.RootElement.EnumerateArray().Select(row=>row.GetProperty("name").GetString()).ToArray();
            CollectionAssert.AreEquivalent(new[]{"Registered","小区团长"},names);
            Assert.AreEqual("no-store",context.Response.Headers.CacheControl.ToString());
        }
        await Assert.ThrowsExactlyAsync<ShopRegistrationException>(()=>service.Role(User(a),ct));
        Assert.IsTrue(await db.ExecuteScalarAsync<bool>("SELECT EXISTS(SELECT 1 FROM dbo.personroles pr JOIN dbo.person p ON p.id=pr.person_id JOIN dbo.customerrole r ON r.id=pr.customerrole_id WHERE p.personguid=@a AND r.systemname='CommunityCaptains')",new {a}));
        var owner = await OwnerAsync();
        await db.ExecuteAsync("""
            INSERT INTO dbo.personroles(person_id,customerrole_id)
            SELECT p.id,r.id FROM dbo.person p CROSS JOIN dbo.customerrole r
            WHERE p.personguid=@owner AND r.systemname='ShopAdministrators' ON CONFLICT DO NOTHING
            """,new {owner});
        var shop = await Repository.RegisterShopAsync(Shop(owner), ct);
        Assert.IsNull((await Repository.GetManagedShopsAsync(shop.Id,ct)).Single().CommunityDistrictId);
        await Assert.ThrowsExactlyAsync<ShopRegistrationException>(()=>Send(first.Id,a,new(){Action="shop",ShopId=shop.Id,Text="团长不能自行分配店铺"}));
        await Send(first.Id, admin, new() { Action = "shop", ShopId = shop.Id, Text = "现场核实辖区归属" });
        var managed=(await Repository.GetManagedShopsAsync(shop.Id,ct)).Single();
        Assert.AreEqual(first.Id,managed.CommunityDistrictId);Assert.AreEqual(first.Name,managed.CommunityDistrictName);
        Assert.IsTrue((await Repository.GetShopDistrictOptionsAsync(ct)).Any(x=>x.Id==first.Id&&x.Name==first.Name));
        CollectionAssert.AreEqual(new[]{shop.Id},(await service.Read(User(a),ct)).Shops.Select(x=>x.Id).ToArray());
        await Send(first.Id, a, new() { Action = "create-work", Kind = "投诉", Name = "经营投诉", Text = "双方陈述和调查证据", ShopId = shop.Id });
        first = await District(first.Id);
        var workId=first.Work.Single().Id;
        await Send(first.Id,a,new() {Action="office",Office=new("社区甲办公室","9:00—17:00","办公电话"),Text="办公地点登记"});
        await Send(first.Id,a,new() {Action="attach",ItemId=workId,FileName="调查.pdf",ContentType="application/pdf",Data="%PDF-1.7"u8.ToArray(),Text="证据"});
        first=await District(first.Id);var file=first.Work.Single().Files.Single();
        Assert.AreEqual("调查.pdf",(await service.File(User(a),first.Id,file.Id,ct)).Info.Name);
        await Assert.ThrowsExactlyAsync<ShopRegistrationException>(()=>service.File(User(owner),first.Id,file.Id,ct));
        await Send(first.Id,a,new() {Action="notice",Kind="活动",Name="便民服务日",Text="自愿参加"});
        var portal=await service.ServiceRead(User(owner),ct);Assert.HasCount(1,portal.Districts);
        Assert.AreEqual("社区甲办公室",portal.Districts[0].Office.Address);
        var notice=portal.Districts[0].Notices.Single();
        await service.ServiceCommand(User(owner),first.Id,new() {Action="join",ItemId=notice.Id},ct);
        Assert.IsTrue((await service.ServiceRead(User(owner),ct)).Districts[0].Notices[0].Joined);
        await service.ServiceCommand(User(owner),first.Id,new() {Action="service-work",Kind="咨询",Name="服务咨询",Text="请协助",ShopId=shop.Id},ct);
        Assert.IsTrue((await service.ServiceRead(User(owner),ct)).Districts[0].Work.Any(w=>w.Title=="服务咨询"));
        await Assert.ThrowsExactlyAsync<ShopRegistrationException>(()=>service.ServiceCommand(User(b),first.Id,new() {Action="join",ItemId=notice.Id},ct));
        first=await District(first.Id);
        await Send(first.Id, a, new() { Action = "propose", Kind = "停店", ItemId = workId, ShopId = shop.Id, Text = "调查核实后停店" });
        first = await District(first.Id); var decision = first.Decisions.Single().Id;
        await Send(first.Id, a, new() { Action = "confirm", ItemId = decision, Text = "团长确认" });
        var denied = await Assert.ThrowsExactlyAsync<ShopRegistrationException>(() => Send(first.Id, a, new() { Action = "execute", ItemId = decision, Text = "尚无管理员一致意见" }));
        Assert.AreEqual(409, denied.StatusCode);
        Assert.IsFalse(await db.ExecuteScalarAsync<bool>("SELECT isdisabled FROM dbo.shop WHERE id=@id", new { id = shop.Id }));
        await Send(first.Id, admin, new() { Action = "confirm", ItemId = decision, Text = "管理员协商一致" });
        await Send(first.Id, a, new() { Action = "execute", ItemId = decision, Text = "执行停店决定" });
        Assert.IsTrue(await db.ExecuteScalarAsync<bool>("SELECT isdisabled FROM dbo.shop WHERE id=@id", new { id = shop.Id }));
        var revision = await db.ExecuteScalarAsync<long>("SELECT statusrevision FROM dbo.shop WHERE id=@id", new { id = shop.Id });
        await Assert.ThrowsExactlyAsync<ShopRegistrationException>(() => Send(first.Id, a, new() { Action = "execute", ItemId = decision, Text = "重复点击" }));
        Assert.AreEqual(revision, await db.ExecuteScalarAsync<long>("SELECT statusrevision FROM dbo.shop WHERE id=@id", new { id = shop.Id }));

        await Create("社区乙", b); await Create("社区丙", c);
        first = await District(first.Id);
        await Send(first.Id, a, new() { Action = "propose", Kind = "恢复营业", ItemId = workId, ShopId = shop.Id, Text = "整改复查已符合恢复条件" });
        first = await District(first.Id); decision = first.Decisions.Last().Id;
        foreach (var actor in new[] { a, b, c })
        {
            first = await District(first.Id);
            var ack = await service.Command(User(actor), first.Id, new() { Version = first.Version, Action = "confirm", ItemId = decision, Text = "会议协商一致" }, ct);
            Assert.IsEmpty(ack.Work); Assert.IsEmpty(ack.Customers); Assert.IsEmpty(ack.Shops);
        }
        var other = await service.Read(User(b), ct);
        Assert.IsFalse(other.Districts.Any(d => d.Id == first.Id));
        Assert.IsTrue(other.Meetings.Any(m => m.Decision.Id == decision));
        Assert.AreEqual("调查.pdf",(await service.File(User(b),first.Id,file.Id,ct)).Info.Name);
        await Send(first.Id, a, new() { Action = "file", ItemId = decision });
        first = await District(first.Id); Assert.AreEqual("已备案", first.Decisions.Last().State);
        Assert.IsTrue(await db.ExecuteScalarAsync<bool>("SELECT EXISTS(SELECT 1 FROM dbo.platformprivatemessage WHERE topersonguid=@admin AND subject='团长会议处置备案')", new { admin }));
        await Send(first.Id, a, new() { Action = "execute", ItemId = decision, Text = "执行恢复营业" });
        Assert.IsFalse(await db.ExecuteScalarAsync<bool>("SELECT isdisabled FROM dbo.shop WHERE id=@id", new { id = shop.Id }));
        await Send(first.Id, admin, new() { Action = "configure", Name = first.Name, PersonId = b, Text = "更换团长，接续未完成事项" });
        var former = await service.Read(User(a), ct); Assert.IsEmpty(former.Districts); Assert.IsEmpty(former.Meetings);
        Assert.IsFalse((await service.Access(User(a),ct)).Captain);
        Assert.IsFalse((await service.ActiveCaptains(User(admin),ct)).Contains(a));
        Assert.IsTrue((await service.ActiveCaptains(User(admin),ct)).Contains(b));
        Assert.IsFalse(await db.ExecuteScalarAsync<bool>("SELECT EXISTS(SELECT 1 FROM dbo.personroles pr JOIN dbo.person p ON p.id=pr.person_id JOIN dbo.customerrole r ON r.id=pr.customerrole_id WHERE p.personguid=@a AND r.systemname='CommunityCaptains')",new {a}));
        denied = await Assert.ThrowsExactlyAsync<ShopRegistrationException>(() => Send(first.Id, a, new() { Action = "create-work", Kind = "事务", Name = "旧任命", Text = "应拒绝" }));
        Assert.AreEqual(403, denied.StatusCode);
        Assert.IsTrue((await District(first.Id)).Work.Any(w => w.Title == "经营投诉"));
        await Send(first.Id,admin,new() {Action="revoke-captain",Text="测试撤销本区任命，保留其他辖区任命"});
        Assert.IsNull((await District(first.Id)).CaptainId);
        Assert.IsTrue((await service.Access(User(b),ct)).Captain);
        Assert.IsTrue(await db.ExecuteScalarAsync<bool>("SELECT count(*)>10 FROM community.audit WHERE district_id=@id", new { id = first.Id }));
    }
    private sealed class CommunityUnusedHttpClients : IHttpClientFactory
    { public HttpClient CreateClient(string name) => throw new InvalidOperationException("此测试不调用身份服务。"); }
    private sealed class CommunityRoleHttpClients(HttpClient client):IHttpClientFactory
    {public HttpClient CreateClient(string name)=>client;}
    private sealed class CommunityRoleCatalogHandler:HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request,CancellationToken ct)
        {
            Assert.AreEqual("/api/identity/admin/customers/roles",request.RequestUri!.AbsolutePath);
            Assert.AreEqual("role-fixture",request.Headers.Authorization?.Parameter);
            return Task.FromResult(new HttpResponseMessage(System.Net.HttpStatusCode.OK){Content=new StringContent(
                """[{"id":"registered","name":"Registered","normalizedName":"REGISTERED","memberCount":0}]""",System.Text.Encoding.UTF8,"application/json")});
        }
    }
}
