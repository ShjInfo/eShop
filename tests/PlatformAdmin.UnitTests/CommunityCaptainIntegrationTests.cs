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
    public async Task CustomerCommunityPilotRequiresAssignedCustomerAndShowsOnlyOwnProgress()
    {
        var ct = CancellationToken.None;
        var admin = await OwnerAsync();
        var captain = await OwnerAsync();
        var member = await OwnerAsync();
        var neighbor = await OwnerAsync();
        var outsider = await OwnerAsync();
        await using var db = new NpgsqlConnection(ConnectionString);
        await db.ExecuteAsync("""
            INSERT INTO dbo.personroles(person_id, customerrole_id)
            SELECT p.id, r.id FROM dbo.person p CROSS JOIN dbo.customerrole r
            WHERE p.personguid = @admin AND r.systemname = 'PlatformAdministrators'
            ON CONFLICT DO NOTHING
            """, new { admin });
        ClaimsPrincipal User(Guid id) => new(new ClaimsIdentity(
            new[] { new Claim("global_person_id", id.ToString()), new Claim(ClaimTypes.Role, "Registered") }
                .Concat(id == admin ? [new Claim(ClaimTypes.Role, "PlatformAdministrators")] : Array.Empty<Claim>()), "test"));

        var settings = Configuration;
        var service = new CommunityCaptainService(settings, new CommunityUnusedHttpClients());
        var district = await service.Create(User(admin), new() { Name = "试点甲", Text = "隔离验收" }, ct);
        var elsewhere = await service.Create(User(admin), new() { Name = "试点外乙", Text = "隔离验收" }, ct);
        async Task Change(Guid actor, Guid id, CommunityCommand command)
        {
            var current = (await service.Read(User(admin), ct)).Districts.Single(d => d.Id == id);
            await service.Command(User(actor), id, command with { Version = current.Version }, ct);
        }

        var closed = await Assert.ThrowsExactlyAsync<ShopRegistrationException>(() => service.ServiceRead(User(member), ct, customerPilot: true));
        Assert.AreEqual(404, closed.StatusCode);
        settings["CommunityService:PilotDistrictId"] = district.Id.ToString();
        await Change(admin, district.Id, new() { Action = "appoint", PersonId = captain, Text = "正式任命" });
        await Change(admin, district.Id, new() { Action = "customer", PersonId = member, Text = "确认归属" });
        await Change(admin, district.Id, new() { Action = "customer", PersonId = neighbor, Text = "确认归属" });
        await Change(captain, district.Id, new() { Action = "office", Office = new("试点办公室", "09:00—17:00", "隔离电话"), Text = "配置办公室" });

        Assert.IsEmpty((await service.ServiceRead(User(outsider), ct, customerPilot: true)).Districts);
        await db.ExecuteAsync("""
            INSERT INTO dbo.personroles(person_id, customerrole_id)
            SELECT p.id, r.id FROM dbo.person p CROSS JOIN dbo.customerrole r
            WHERE p.personguid = @outsider AND r.systemname = 'ShopAdministrators'
            ON CONFLICT DO NOTHING
            """, new { outsider });
        var store = await Repository.RegisterShopAsync(Shop(outsider), ct);
        await Change(admin, district.Id, new() { Action = "shop", ShopId = store.Id, Text = "确认店铺归属" });
        CollectionAssert.AreEqual(new[] { store.Id }, await service.TradeReminderShopsAsync(User(member), ct));
        Assert.IsNull(await service.TradeReminderShopsAsync(User(outsider), ct));
        Assert.HasCount(1, (await service.ServiceRead(User(outsider), ct)).Districts);
        Assert.IsEmpty((await service.ServiceRead(User(outsider), ct, customerPilot: true)).Districts);
        var portal = (await service.ServiceRead(User(member), ct, customerPilot: true)).Districts.Single();
        Assert.AreEqual(district.Id, portal.Id);
        Assert.AreEqual("试点办公室", portal.Office.Address);
        await Change(captain, district.Id, new() { Action = "notice", Kind = "活动", Name = "隔离活动", Text = "顾客可见并报名" });
        var notice = (await service.ServiceRead(User(member), ct, customerPilot: true)).Districts.Single().Notices.Single();
        Assert.AreEqual("隔离活动", notice.Title);
        Assert.IsFalse(notice.Read);
        Assert.IsFalse(notice.Joined);
        await service.ServiceCommand(User(member), district.Id, new() { Action = "read-notice", ItemId = notice.Id }, ct, customerPilot: true);
        notice = (await service.ServiceRead(User(member), ct, customerPilot: true)).Districts.Single().Notices.Single();
        Assert.IsTrue(notice.Read);
        await service.ServiceCommand(User(member), district.Id, new() { Action = "join", ItemId = notice.Id }, ct, customerPilot: true);
        notice = (await service.ServiceRead(User(member), ct, customerPilot: true)).Districts.Single().Notices.Single();
        Assert.IsTrue(notice.Joined);
        await service.ServiceCommand(User(member), district.Id, new() { Action = "leave", ItemId = notice.Id }, ct, customerPilot: true);
        notice = (await service.ServiceRead(User(member), ct, customerPilot: true)).Districts.Single().Notices.Single();
        Assert.IsFalse(notice.Joined);
        Assert.HasCount(1, (await service.ServiceRead(User(member), ct)).Districts.Single().Notices);
        var outsideScope = await Assert.ThrowsExactlyAsync<ShopRegistrationException>(() => service.ServiceCommand(
            User(member), district.Id, new() { Action = "service-work", Kind = "需求", Name = "超出试点", Text = "验收拦截" }, ct, customerPilot: true));
        Assert.AreEqual(400, outsideScope.StatusCode);
        var submit = new CommunityCommand { Action = "service-work", Kind = "投诉", Name = "试点事项", Text = "隔离业务验收" };
        foreach (var (actor, id) in new[] { (member, elsewhere.Id), (outsider, district.Id) })
        {
            var denied = await Assert.ThrowsExactlyAsync<ShopRegistrationException>(
                () => service.ServiceCommand(User(actor), id, submit, ct, customerPilot: true));
            Assert.AreEqual(403, denied.StatusCode);
        }
        await service.ServiceCommand(User(member), district.Id, submit, ct, customerPilot: true);
        var work = (await service.ServiceRead(User(member), ct, customerPilot: true)).Districts.Single().Work.Single();
        Assert.AreEqual("待受理", work.State);
        Assert.IsEmpty((await service.ServiceRead(User(neighbor), ct, customerPilot: true)).Districts.Single().Work);
        await Change(captain, district.Id, new() { Action = "work", ItemId = work.Id, State = "办理中", Text = "团长已受理" });
        Assert.AreEqual("办理中", (await service.ServiceRead(User(member), ct, customerPilot: true)).Districts.Single().Work.Single().State);
        await Change(captain, district.Id, new() { Action = "work", ItemId = work.Id, State = "已办结", Text = "事项办结后交接" });
        await Change(admin, district.Id, new() { Action = "customer", PersonId = member, Active = false, Text = "取消原归属" });
        Assert.IsEmpty((await service.ServiceRead(User(member), ct, customerPilot: true)).Districts);
        await Change(admin, elsewhere.Id, new() { Action = "customer", PersonId = member, Text = "确认归属" });
        var revoked = await Assert.ThrowsExactlyAsync<ShopRegistrationException>(() => service.ServiceCommand(User(member), district.Id, submit, ct, customerPilot: true));
        Assert.AreEqual(403, revoked.StatusCode);
        await Change(admin, district.Id, new() { Action = "revoke-captain", Text = "隔离验收结束" });
        await DeactivateResidualDistrictsAsync(db, service, admin);
    }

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
        await DeactivateResidualDistrictsAsync(db, service, admin);
    }
    // 共享隔离库串行执行：用例收尾停用残留活跃小区（保留行与审计），避免污染其他用例的
    // 协商参与者判定与团长角色计数。费用报表用例的两个小区由其自身收尾停用，此处按名称排除，
    // 防止执行顺序变化时误停用其仍在断言的小区。
    private static async Task DeactivateResidualDistrictsAsync(NpgsqlConnection db, CommunityCaptainService service, Guid admin)
    {
        var districts = (await service.Read(new ClaimsPrincipal(new ClaimsIdentity(new[]
        {
            new Claim("global_person_id", admin.ToString()),
            new Claim(ClaimTypes.Role, "Registered"),
            new Claim(ClaimTypes.Role, "PlatformAdministrators")
        }, "test")), CancellationToken.None)).Districts.Where(d => d.Active).ToArray();
        if (districts.Length == 0) return;
        await db.ExecuteAsync("""
            UPDATE community.district SET document=jsonb_set(document,'{active}','false')
            WHERE id=ANY(@ids) AND COALESCE(document->>'name','') NOT IN ('收费测试小区','集采小区')
            """, new { ids = districts.Select(d => d.Id).ToArray() });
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
