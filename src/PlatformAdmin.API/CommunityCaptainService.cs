using System.Security.Claims;
using System.Text.Json;
using Dapper;
using eShop.Community;
using Npgsql;

namespace eShop.PlatformAdmin.API;

internal sealed class CommunityCaptainService(IConfiguration configuration, IHttpClientFactory clients)
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);
    private sealed record Stored(string Document);
    private sealed record PersonRow(Guid Id, string Name, bool Active, bool Admin);
    private sealed class Session(NpgsqlConnection db, NpgsqlTransaction tx, CommunityActor actor,
        PersonRow[] people, CommunityDistrict[] districts, CommunityShop[] shops) : IAsyncDisposable
    {
        internal NpgsqlConnection Db = db;
        internal NpgsqlTransaction Tx = tx;
        internal CommunityActor Actor = actor;
        internal PersonRow[] People = people;
        internal CommunityDistrict[] Districts = districts;
        internal CommunityShop[] Shops = shops;
        public async ValueTask DisposeAsync() { await Tx.DisposeAsync(); await Db.DisposeAsync(); }
    }
    private async Task<Session> Open(ClaimsPrincipal user, CancellationToken ct)
    {
        CommunityCaptainRules.Require(user.Identity?.IsAuthenticated == true && user.IsInRole("Registered") && !user.IsInRole("Guests") &&
            Guid.TryParse(user.FindFirstValue("global_person_id"), out _), "请使用已关联平台人员的正式账号。", 403);
        var id = Guid.Parse(user.FindFirstValue("global_person_id")!);
        var db = new NpgsqlConnection(configuration.GetConnectionString("platformdb"));
        await db.OpenAsync(ct);
        var tx = await db.BeginTransactionAsync(ct);
        try
        {
            // Appointment, territory changes and execution share one lock. Revocation cannot race a command.
            await db.ExecuteAsync(new CommandDefinition("SELECT pg_advisory_xact_lock(751028914)", transaction: tx, cancellationToken: ct));
            var people = (await db.QueryAsync<PersonRow>(new CommandDefinition("""
                SELECT p.personguid Id, coalesce(nullif(p.username,''),p.personguid::text) Name,p.active Active,
                    EXISTS(SELECT 1 FROM dbo.personroles pr JOIN dbo.customerrole r ON r.id=pr.customerrole_id
                        WHERE pr.person_id=p.id AND r.active AND r.systemname IN ('Administrators','PlatformAdministrators')) Admin
                FROM dbo.person p WHERE NOT p.deleted
                """, transaction: tx, cancellationToken: ct))).ToArray();
            var person = people.SingleOrDefault(p => p.Id == id && p.Active);
            CommunityCaptainRules.Require(person is not null, "平台人员已停用或不存在。", 403);
            var stored = await db.QueryAsync<Stored>(new CommandDefinition("SELECT document::text Document FROM community.district ORDER BY id FOR UPDATE", transaction: tx, cancellationToken: ct));
            var districts = stored.Select(s => JsonSerializer.Deserialize<CommunityDistrict>(s.Document, Json)!).ToArray();
            var shops = (await db.QueryAsync<CommunityShop>(new CommandDefinition("""
                SELECT s.id,s.name,s.isdisabled Disabled,
                    trim(concat(a.city,' ',a.address1,' ',a.address2)) Address,coalesce(p.username,'') OwnerName,
                    CASE WHEN s.showphone THEN coalesce(s.phone,'') ELSE '' END Contact
                FROM dbo.shop s LEFT JOIN dbo.address a ON a.id=s.addressid LEFT JOIN dbo.person p ON p.id=s.ownerid ORDER BY s.name,s.id
                """, transaction: tx, cancellationToken: ct))).ToArray();
            return new(db, tx, new(id, person!.Name, person.Admin && user.IsInRole("PlatformAdministrators")), people, districts, shops);
        }
        catch { await tx.DisposeAsync(); await db.DisposeAsync(); throw; }
    }
    internal async Task<CommunitySnapshot> Read(ClaimsPrincipal user, CancellationToken ct)
    {
        await using var s = await Open(user, ct);
        var owned = s.Districts.Where(d => s.Actor.Admin || CommunityCaptainRules.Captain(d, s.Actor)).ToArray();
        var meetings = s.Districts.Where(d => d.Active).SelectMany(d => d.Decisions
            .Where(x => x.Participants.Any(p => p.Id == s.Actor.Id) && s.Districts.Any(a => CommunityCaptainRules.Captain(a, s.Actor)) || x.JointWithAdmin && s.Actor.Admin)
            .Select(x => new CommunityMeeting(d.Id, d.Name, d.Version, x))).ToArray();
        var visiblePeople = s.Actor.Admin ? s.People : s.People.Where(p => owned.Any(d => d.Customers.Contains(p.Id) || d.CaptainId == p.Id || d.Work.Any(w=>w.CustomerId==p.Id))).ToArray();
        return new(s.Actor, owned, meetings, visiblePeople.Select(p => new CommunityPerson(p.Id, p.Name)).ToArray(),
            s.Shops.Where(x => s.Actor.Admin || owned.Any(d => d.Shops.Contains(x.Id))).ToArray(), s.Districts.Count(d => d.Active));
    }
    internal async Task<CommunityAccess> Access(ClaimsPrincipal user,CancellationToken ct)
    {
        await using var s=await Open(user,ct);
        return new(s.Actor.Admin,s.Districts.Any(d=>CommunityCaptainRules.Captain(d,s.Actor)),
            user.IsInRole("PlatformProcurementFinance"));
    }
    internal async Task<CommunityCenterSuggestion> SuggestCenter(ClaimsPrincipal user,Guid id,CancellationToken ct)
    {
        await using var s=await Open(user,ct);
        CommunityCaptainRules.Require(s.Actor.Admin,"仅平台管理员可以设置小区中心。",403);
        var district=s.Districts.SingleOrDefault(d=>d.Id==id)??throw new ShopRegistrationException("小区不存在。",404);
        var locations=await s.Db.QueryAsync<CommunityCenter>(new CommandDefinition("""
            WITH latest AS (
                SELECT DISTINCT ON (ShopId) ShopId,Status,HostingMode,Latitude,Longitude
                FROM dbo.ShopApplication WHERE ShopId=ANY(@shops)
                ORDER BY ShopId,CreatedOnUtc DESC,Id DESC
            )
            SELECT l.Latitude,l.Longitude FROM latest l
            JOIN dbo.Shop s ON s.Id=l.ShopId
            JOIN dbo.Person p ON p.Id=s.OwnerId AND p.Active AND NOT p.Deleted
            WHERE l.Status=2 AND l.HostingMode='platform' AND NOT s.IsDisabled
                AND s.DatabaseProvisioningStatus=2
            """,new{shops=district.Shops.Distinct().ToArray()},s.Tx,cancellationToken:ct));
        var points=locations.Where(CommunityCenterCalculator.Valid).ToArray();
        return new(district.Id,district.Version,district.Shops.Distinct().Count(),points.Length,CommunityCenterCalculator.Calculate(points));
    }
    internal async Task<CommunityRoleSummary> Role(ClaimsPrincipal user,CancellationToken ct)
    {
        await using var s=await Open(user,ct);
        CommunityCaptainRules.Require(s.Actor.Admin,"仅管理员可以查看团长角色目录。",403);
        var count=s.Districts.Where(d=>d.Active&&d.CaptainId.HasValue&&s.People.Any(p=>p.Id==d.CaptainId&&p.Active)).Select(d=>d.CaptainId).Distinct().Count();
        return new(CommunityCaptainRole.Id,CommunityCaptainRole.Name,CommunityCaptainRole.SystemName.ToUpperInvariant(),count);
    }
    internal async Task<HashSet<Guid>> ActiveCaptains(ClaimsPrincipal user,CancellationToken ct)
    {
        await using var s=await Open(user,ct);
        CommunityCaptainRules.Require(s.Actor.Admin,"仅管理员可以查看客户角色。",403);
        return s.Districts.Where(d=>d.Active&&d.CaptainId.HasValue&&s.People.Any(p=>p.Id==d.CaptainId&&p.Active))
            .Select(d=>d.CaptainId!.Value).ToHashSet();
    }
    internal async Task<IResult> ChangeIdentityRoles(ClaimsPrincipal user,Guid? person,bool administrator,Func<Task<IResult>> save,CancellationToken ct)
    {
        await using var s=await Open(user,ct);
        CommunityCaptainRules.Require(s.Actor.Admin,"仅管理员可以编辑客户角色。",403);
        CommunityCaptainRules.Require(!administrator||!person.HasValue||!s.Districts.Any(d=>d.Active&&d.CaptainId==person),
            "本客户仍担任小区团长，请先撤销团长任命，再授予管理员角色。",409);
        var result=await save();
        if(result is not Microsoft.AspNetCore.Http.HttpResults.ContentHttpResult{StatusCode:200,ResponseContent:not null} content)return result;
        using var json=JsonDocument.Parse(content.ResponseContent);var root=json.RootElement;
        if(root.GetProperty("personGuid").ValueKind!=JsonValueKind.String)return result;
        var id=root.GetProperty("personGuid").GetGuid();var name=root.GetProperty("username").GetString();
        var roles=root.GetProperty("roles").EnumerateArray().Select(x=>x.GetString()!).ToArray();
        var options=root.GetProperty("options").EnumerateArray().Select(x=>x.GetString()!).Where(x=>x!="CommunityCaptains").ToArray();
        await s.Db.ExecuteAsync(new CommandDefinition("""
            INSERT INTO dbo.person(personguid,username,passwordformatid,istaxexempt,active,deleted,star,issystemaccount,createdonutc,lastactivitydateutc)
            VALUES(@id,@name,1,false,true,false,0,false,CURRENT_TIMESTAMP,CURRENT_TIMESTAMP)
            ON CONFLICT(personguid) DO NOTHING;
            INSERT INTO dbo.customerrole(name,freeshipping,taxexempt,active,issystemrole,systemname)
            SELECT role,false,false,true,true,role FROM unnest(@options::text[]) role
            WHERE NOT EXISTS(SELECT 1 FROM dbo.customerrole r WHERE r.systemname=role);
            DELETE FROM dbo.personroles pr USING dbo.person p,dbo.customerrole r
            WHERE pr.person_id=p.id AND pr.customerrole_id=r.id AND p.personguid=@id AND r.systemname=ANY(@options);
            INSERT INTO dbo.personroles(person_id,customerrole_id)
            SELECT p.id,r.id FROM dbo.person p CROSS JOIN dbo.customerrole r
            WHERE p.personguid=@id AND r.systemname=ANY(@roles) ON CONFLICT DO NOTHING;
            """,new{id,name,roles,options},s.Tx,cancellationToken:ct));
        await s.Tx.CommitAsync(ct);return result;
    }
    internal async Task<CommunityPerson> ResolveCandidate(HttpContext context,CommunityCommand input,CancellationToken ct)
    {
        await using var s=await Open(context.User,ct);
        CommunityCaptainRules.Require(s.Actor.Admin,"仅管理员可以查找团长候选账号。",403);
        var username=CommunityCaptainRules.Text(input.Name,200);
        var authority=configuration["Identity:Url"]?.TrimEnd('/');
        CommunityCaptainRules.Require(!string.IsNullOrWhiteSpace(authority),"身份服务尚未配置。",503);
        using var request=new HttpRequestMessage(HttpMethod.Post,authority+"/api/identity/admin/community-captains/resolve") {Content=JsonContent.Create(new {Username=username})};
        if(!System.Net.Http.Headers.AuthenticationHeaderValue.TryParse(context.Request.Headers.Authorization,out var authorization))throw new ShopRegistrationException("请刷新管理员身份。",401);
        request.Headers.Authorization=authorization;
        using var response=await clients.CreateClient("ShopOwnerAuthorization").SendAsync(request,ct);
        CommunityCaptainRules.Require(response.IsSuccessStatusCode,response.StatusCode==System.Net.HttpStatusCode.BadRequest?"未找到可任命的有效注册账号，管理员账号不能兼任团长。":"候选账号核验失败，请刷新后重试。",response.StatusCode==System.Net.HttpStatusCode.BadRequest?400:503);
        var person=await response.Content.ReadFromJsonAsync<CommunityPerson>(ct)??throw new ShopRegistrationException("身份服务未返回有效的账号资料。",503);
        CommunityCaptainRules.Require(person.Id!=Guid.Empty,"候选账号尚未关联统一人员身份。",409);
        await s.Db.ExecuteAsync(new CommandDefinition("""
            INSERT INTO dbo.person(personguid,username,passwordformatid,istaxexempt,active,deleted,star,issystemaccount,createdonutc,lastactivitydateutc)
            VALUES(@id,@name,1,false,true,false,0,false,CURRENT_TIMESTAMP,CURRENT_TIMESTAMP)
            ON CONFLICT(personguid) DO UPDATE SET username=excluded.username WHERE NOT dbo.person.deleted;
            """,new {id=person.Id,name=person.Name},s.Tx,cancellationToken:ct));
        await s.Tx.CommitAsync(ct);return person;
    }
    internal async Task<CommunityDistrict> Create(ClaimsPrincipal user, CommunityCommand c, CancellationToken ct)
    {
        await using var s = await Open(user, ct);
        CommunityCaptainRules.Require(s.Actor.Admin, "仅管理员可以建立小区。", 403);
        var d = new CommunityDistrict { Name = CommunityCaptainRules.Text(c.Name, 100),Center=c.Center is null?new():CommunityCaptainRules.ValidCenter(c.Center) };
        CommunityCaptainRules.Require(!s.Districts.Any(x => x.Name == d.Name), "同名小区已存在。");
        d.History.Add(new(s.Actor.Id, s.Actor.Name, "建立小区", CommunityCaptainRules.Text(c.Text), DateTimeOffset.UtcNow));
        await Save(s, d, "create", ct); await s.Tx.CommitAsync(ct); return d;
    }
    internal async Task<CommunityDistrict> Command(ClaimsPrincipal user, Guid id, CommunityCommand c, CancellationToken ct)
    {
        await using var s = await Open(user, ct);
        var d = s.Districts.SingleOrDefault(x => x.Id == id) ?? throw new ShopRegistrationException("小区不存在。", 404);
        if (c.Action == "shop") CommunityCaptainRules.Require(s.Shops.Any(x => x.Id == c.ShopId), "店铺不存在。", 400);
        var activePeople = s.People.Where(p => p.Active).Select(p => new CommunityPerson(p.Id, p.Name)).ToArray();
        if(c.Action=="configure")CommunityCaptainRules.Require(!s.Districts.Any(x=>x.Id!=d.Id&&x.Name==c.Name?.Trim()),"同名小区已存在。");
        var admins = s.People.Where(p => p.Active && p.Admin).Select(p => new CommunityActor(p.Id, p.Name, true)).ToArray();
        CommunityCaptainRules.Apply(d, s.Actor, c, s.Districts, activePeople, admins);
        if(c.Action is "map-promotion-hide" or "map-promotion-restore")
            await s.Db.ExecuteAsync(new CommandDefinition("""
                INSERT INTO dbo.shop_map_promotion_moderation(shop_id,suppressed,reason,district_id,actor_id)
                VALUES(@shop,@suppressed,@reason,@district,@actor)
                ON CONFLICT(shop_id) DO UPDATE SET suppressed=excluded.suppressed,reason=excluded.reason,
                    district_id=excluded.district_id,actor_id=excluded.actor_id,updated_on_utc=now()
                """,new{shop=c.ShopId,suppressed=c.Action=="map-promotion-hide",reason=c.Text.Trim(),district=d.Id,actor=s.Actor.Id},s.Tx,cancellationToken:ct));
        if(c.Action=="propose" && d.Decisions.Last().Measure is "停店" or "恢复营业")
            d.Decisions.Last().TargetStatusRevision=await s.Db.QuerySingleAsync<long>(new CommandDefinition(
                "SELECT statusrevision FROM dbo.shop WHERE id=@id FOR SHARE",new {id=d.Decisions.Last().ShopId},s.Tx,cancellationToken:ct));
        if (c.Action == "attach")
        {
            var work = d.Work.Single(w => w.Id == c.ItemId);
            await s.Db.ExecuteAsync(new CommandDefinition("INSERT INTO community.evidence(id,district_id,work_id,data) VALUES(@id,@district,@work,@data)",
                new { id = work.Files.Last().Id, district = d.Id, work = work.Id, data = c.Data }, s.Tx, cancellationToken: ct));
        }
        if (c.Action == "execute") await Execute(s, d, d.Decisions.Single(x => x.Id == c.ItemId), ct);
        if (c.Action == "notice")
        {
            var notice = d.Notices.Last();
            await Notify(s, d, null, null, notice.Title, notice.Text, ct);
        }
        if (c.Action == "withdraw-notice")
        {
            var notice = d.Notices.Single(n => n.Id == c.ItemId);
            await Notify(s, d, null, null, "通知撤回：" + notice.Title, c.Text, ct);
        }
        if (c.Action == "work")
        {
            var work = d.Work.Single(w => w.Id == c.ItemId);
            if (work.ShopId.HasValue || work.CustomerId.HasValue)
                await Notify(s, d, work.ShopId, work.CustomerId, "小区服务进度：" + work.Title, $"{work.State}\n{c.Text}", ct);
        }
        if(c.Action=="request-assistance")
            foreach(var admin in admins) await Message(s,admin.Id,"小区事务请求协助",$"{d.Name} · {d.Work.Single(w=>w.Id==c.ItemId).Title}\n{c.Text}",ct);
        if (c.Action == "file")
            foreach (var admin in admins)
                await Message(s, admin.Id, "团长会议处置备案", $"{d.Name}：{d.Decisions.Single(x => x.Id == c.ItemId).FilingNumber}。请在团长工作台查阅备案材料。", ct);
        await Save(s, d, c.Action, ct,c); await s.Tx.CommitAsync(ct);
        // A meeting participant receives an acknowledgement, never another district's full document.
        return new CommunityDistrict { Id = d.Id, Name = d.Name, Version = d.Version };
    }
    internal async Task<CommunityFile> File(ClaimsPrincipal user, Guid id, Guid file, CancellationToken ct)
    {
        await using var s = await Open(user, ct);
        var d = s.Districts.SingleOrDefault(x => x.Id == id) ?? throw new ShopRegistrationException("小区不存在。", 404);
        var work = d.Work.SingleOrDefault(w => w.Files.Any(f => f.Id == file)) ?? throw new ShopRegistrationException("证据不存在。", 404);
        var participant = s.Districts.Any(x => CommunityCaptainRules.Captain(x, s.Actor)) &&
            d.Decisions.Any(q => q.Evidence.Any(e=>e.Id==file) && q.Participants.Any(p => p.Id == s.Actor.Id));
        CommunityCaptainRules.Require(s.Actor.Admin || CommunityCaptainRules.Captain(d, s.Actor) || participant, "无权查看该证据。", 403);
        var bytes = await s.Db.QuerySingleAsync<byte[]>(new CommandDefinition("SELECT data FROM community.evidence WHERE id=@file AND district_id=@id AND work_id=@work", new { file, id, work = work.Id }, s.Tx, cancellationToken: ct));
        return new(work.Files.Single(f => f.Id == file), bytes);
    }
    internal async Task<CommunityMapPromotionReview[]> MapPromotionReviews(ClaimsPrincipal user,CancellationToken ct)
    {
        await using var s=await Open(user,ct);
        var owned=s.Districts.Where(d=>CommunityCaptainRules.Captain(d,s.Actor)).ToArray();
        var ids=owned.SelectMany(d=>d.Shops).Distinct().ToArray();
        var rows=await s.Db.QueryAsync<PromotionReviewRow>(new CommandDefinition("""
            SELECT s.id ShopId,p.document::text Document,COALESCE(m.suppressed,false) Suppressed,m.reason
            FROM dbo.shop s LEFT JOIN dbo.shop_map_promotion p ON p.shop_id=s.id LEFT JOIN dbo.shop_map_promotion_moderation m ON m.shop_id=s.id
            WHERE s.id=ANY(@ids)
            """,new{ids},s.Tx,cancellationToken:ct));
        return rows.Select(row=>
        {
            var ad=row.Document is null?ShopMapPromotionSettings.Empty:JsonSerializer.Deserialize<ShopMapPromotionSettings>(row.Document)!;
            return new CommunityMapPromotionReview(owned.Single(d=>d.Shops.Contains(row.ShopId)).Id,row.ShopId,
                s.Shops.Single(shop=>shop.Id==row.ShopId).Name,ad.Enabled,ad.ProductId,ad.Title,ad.Description,row.Document is null?null:ad.StartsAt,row.Document is null?null:ad.EndsAt,row.Suppressed,row.Reason,row.Document is not null);
        }).ToArray();
    }
    private sealed record PromotionReviewRow(int ShopId,string? Document,bool Suppressed,string? Reason);
    internal async Task AuthorizeMapPromotionShop(ClaimsPrincipal user,Guid district,int shop,CancellationToken ct)
    {
        await using var s=await Open(user,ct);
        CommunityCaptainRules.Require(s.Districts.Any(d=>d.Id==district&&CommunityCaptainRules.Captain(d,s.Actor)&&d.Shops.Contains(shop)),"无权查看其他小区的促销材料。",403);
    }
    private static async Task<int[]> OwnedShops(Session s, CancellationToken ct) => (await s.Db.QueryAsync<int>(new CommandDefinition(
        "SELECT s.id FROM dbo.shop s JOIN dbo.person p ON p.id=s.ownerid WHERE p.personguid=@actor", new { actor = s.Actor.Id }, s.Tx, cancellationToken: ct))).ToArray();
    internal async Task<int[]?> TradeReminderShopsAsync(ClaimsPrincipal user, CancellationToken ct)
    {
        if (!Guid.TryParse(configuration["CommunityService:PilotDistrictId"], out var pilot) || pilot == Guid.Empty)
            return null;
        await using var session = await Open(user, ct);
        return session.Districts.SingleOrDefault(d =>
            d.Id == pilot && d.Active && d.CaptainId.HasValue && d.Customers.Contains(session.Actor.Id))?.Shops.ToArray();
    }


    internal async Task<Guid[]> PickupPilotMembersAsync(int shopId, CancellationToken ct)
    {
        if (!Guid.TryParse(configuration["CommunityService:PilotDistrictId"], out var pilot) || pilot == Guid.Empty)
            return [];
        await using var db = new NpgsqlConnection(configuration.GetConnectionString("platformdb"));
        var document = await db.ExecuteScalarAsync<string>(new CommandDefinition(
            "SELECT document::text FROM community.district WHERE id=@pilot", new { pilot }, cancellationToken: ct));
        if (document is null || JsonSerializer.Deserialize<CommunityDistrict>(document, Json) is not
            { Active: true, CaptainId: not null } district || !district.Shops.Contains(shopId)) return [];
        return (await db.QueryAsync<Guid>(new CommandDefinition("""
            SELECT personguid FROM dbo.person WHERE personguid=ANY(@customers) AND active AND NOT deleted
            """, new { customers = district.Customers.ToArray() }, cancellationToken: ct))).ToArray();
    }

    private Guid CustomerPilotDistrict()
    {
        if (Guid.TryParse(configuration["CommunityService:PilotDistrictId"], out var district) && district != Guid.Empty)
            return district;
        throw new ShopRegistrationException("本小区服务暂未开放。", 404);
    }

    internal async Task<CommunityServiceSnapshot> ServiceRead(ClaimsPrincipal user, CancellationToken ct, bool customerPilot = false)
    {
        await using var s = await Open(user, ct);
        var pilotDistrict = customerPilot ? CustomerPilotDistrict() : (Guid?)null;
        var shops = customerPilot ? [] : await OwnedShops(s, ct);
        return new(s.Districts.Where(d => d.Active && (customerPilot
                ? d.Id == pilotDistrict && d.CaptainId.HasValue && d.Customers.Contains(s.Actor.Id)
                : d.Customers.Contains(s.Actor.Id) || d.Shops.Intersect(shops).Any()))
            .Select(d => new CommunityServiceDistrict(d.Id, d.Name, d.CaptainName, d.Office,
                d.Notices.Where(n => !n.Withdrawn).Select(n => new CommunityServiceNotice(n.Id,n.Kind,n.Title,n.Text,n.ReadBy.Contains(s.Actor.Id),n.Participants.Contains(s.Actor.Id))).ToArray(),
                d.Work.Where(w => w.CustomerId == s.Actor.Id || w.ShopId.HasValue && shops.Contains(w.ShopId.Value))
                    .Select(w => new CommunityServiceWork(w.Id,w.Kind,w.Title,w.State)).ToArray())).ToArray());
    }
    internal async Task<CommunityDistrict> ServiceCommand(ClaimsPrincipal user, Guid id, CommunityCommand c, CancellationToken ct, bool customerPilot = false)
    {
        await using var s = await Open(user, ct);
        if (customerPilot)
        {
            CommunityCaptainRules.Require(id == CustomerPilotDistrict() && !c.ShopId.HasValue, "无权办理该小区的服务事项。", 403);
            CommunityCaptainRules.Require(
                (c.Action is "read-notice" or "join" or "leave") ||
                (c.Action == "service-work" && c.Kind is "咨询" or "投诉"),
                "试点仅受理咨询、投诉、通知已读和活动报名。", 400);
        }
        var shops = customerPilot ? [] : await OwnedShops(s, ct);
        var d = s.Districts.SingleOrDefault(x => x.Id == id && x.Active) ?? throw new ShopRegistrationException("小区不存在或已暂停。",404);
        var allowed = customerPilot
            ? d.CaptainId.HasValue && d.Customers.Contains(s.Actor.Id)
            : d.Customers.Contains(s.Actor.Id) || d.Shops.Intersect(shops).Any();
        CommunityCaptainRules.Require(allowed, "尚未确认与本小区的服务关系。",403);
        var text = c.Text ?? "";
        if(c.Action == "service-work")
        {
            CommunityCaptainRules.Require(c.Kind is "咨询" or "需求" or "投诉" or "申诉", "服务事项类型无效。",400);
            CommunityCaptainRules.Require(!c.ShopId.HasValue || shops.Contains(c.ShopId.Value) && d.Shops.Contains(c.ShopId.Value), "只能关联自己的辖区店铺。",403);
            d.Work.Add(new() { Kind=c.Kind,Title=CommunityCaptainRules.Text(c.Name,200),Detail=CommunityCaptainRules.Text(c.Text),
                CustomerId=s.Actor.Id,ShopId=c.ShopId,Records=[new(s.Actor.Id,s.Actor.Name,"用户提交",text.Trim(),DateTimeOffset.UtcNow)] });
            if(d.CaptainId.HasValue) await Message(s,d.CaptainId.Value,"小区服务待受理",$"{s.Actor.Name}：{c.Name}\n{c.Text}",ct);
        }
        else if(c.Action is "read-notice" or "join" or "leave")
        {
            var notice=d.Notices.SingleOrDefault(n=>n.Id==c.ItemId&&!n.Withdrawn)??throw new ShopRegistrationException("通知已撤回或不存在。",404);
            if(!notice.ReadBy.Contains(s.Actor.Id))notice.ReadBy.Add(s.Actor.Id);
            if(c.Action!="read-notice")
            {
                CommunityCaptainRules.Require(notice.Kind=="活动","该通知不是报名活动。",400);
                if(c.Action=="join"&&!notice.Participants.Contains(s.Actor.Id))notice.Participants.Add(s.Actor.Id);
                if(c.Action=="leave")notice.Participants.Remove(s.Actor.Id);
            }
            text=notice.Title;
        }
        else throw new ShopRegistrationException("不支持的服务操作。",400);
        d.Version++;d.History.Add(new(s.Actor.Id,s.Actor.Name,c.Action,text,DateTimeOffset.UtcNow));
        await Save(s,d,c.Action,ct,c);await s.Tx.CommitAsync(ct);
        return new() { Id=d.Id,Name=d.Name,Version=d.Version };
    }
    private static async Task Save(Session s, CommunityDistrict d, string action, CancellationToken ct,CommunityCommand? command=null)
    {
        var document = JsonSerializer.Serialize(d, Json);
        await s.Db.ExecuteAsync(new CommandDefinition("""
            INSERT INTO community.district(id,document,version) VALUES(@id,CAST(@document AS jsonb),@version)
            ON CONFLICT(id) DO UPDATE SET document=excluded.document,version=excluded.version,updated_at=CURRENT_TIMESTAMP;
            INSERT INTO community.audit(district_id,actor_id,action,version,detail)
            VALUES(@id,@actor,@action,@version,CAST(@detail AS jsonb));
            """, new { id = d.Id, document, version = d.Version, actor = s.Actor.Id, action,
                detail = JsonSerializer.Serialize(new {Entry=d.History.Last(),Command=command is null?null:command with {Data=[]},
                    d.CaptainId,d.CaptainName,d.Active,d.Office,d.Shops,d.Customers,
                    Work=action=="create-work"||action=="service-work"?d.Work.Last():d.Work.SingleOrDefault(w=>w.Id==command?.ItemId),
                    Decision=action=="propose"?d.Decisions.Last():d.Decisions.SingleOrDefault(q=>q.Id==command?.ItemId)}, Json) }, s.Tx, cancellationToken: ct));
        if(action is "configure" or "appoint" or "revoke-captain")await s.Db.ExecuteAsync(new CommandDefinition("""
            DELETE FROM dbo.personroles pr USING dbo.customerrole r,dbo.person p
            WHERE pr.customerrole_id=r.id AND pr.person_id=p.id AND r.systemname='CommunityCaptains'
              AND NOT EXISTS(SELECT 1 FROM community.district d WHERE (d.document->>'active')::boolean AND d.document->>'captainId'=p.personguid::text);
            INSERT INTO dbo.personroles(person_id,customerrole_id)
            SELECT p.id,r.id FROM dbo.person p CROSS JOIN dbo.customerrole r
            WHERE r.systemname='CommunityCaptains' AND p.active AND NOT p.deleted
              AND EXISTS(SELECT 1 FROM community.district d WHERE (d.document->>'active')::boolean AND d.document->>'captainId'=p.personguid::text)
            ON CONFLICT DO NOTHING;
            """,transaction:s.Tx,cancellationToken:ct));
    }
    private static Task Message(Session s, Guid person, string title, string text, CancellationToken ct) => s.Db.ExecuteAsync(new CommandDefinition("""
        INSERT INTO dbo.platformprivatemessage(id,threadid,frompersonguid,fromname,topersonguid,subject,text)
        VALUES(@id,@id,@actor,@name,@person,@title,@text)
        """, new { id = Guid.NewGuid(), actor = s.Actor.Id, name = s.Actor.Name + "（小区团长工作台）", person, title, text }, s.Tx, cancellationToken: ct));
    private static async Task Notify(Session s, CommunityDistrict d, int? shop, Guid? person, string title, string text, CancellationToken ct)
    {
        var recipients = new HashSet<Guid>();
        if (person.HasValue) recipients.Add(person.Value);
        var shops = shop.HasValue ? new[] { shop.Value } : person.HasValue ? [] : d.Shops.ToArray();
        if (shops.Length > 0)
        {
            var owners = await s.Db.QueryAsync<Guid>(new CommandDefinition("SELECT p.personguid FROM dbo.shop s JOIN dbo.person p ON p.id=s.ownerid WHERE s.id=ANY(@shops)", new { shops }, s.Tx, cancellationToken: ct));
            foreach (var owner in owners) recipients.Add(owner);
        }
        if (!shop.HasValue && !person.HasValue) recipients.UnionWith(d.Customers);
        foreach (var recipient in recipients) await Message(s, recipient, title, text, ct);
    }
    private async Task Execute(Session s, CommunityDistrict d, CommunityDecision decision, CancellationToken ct)
    {
        if (decision.Measure is "停店" or "恢复营业")
        {
            CommunityCaptainRules.Require(decision.TargetStatusRevision.HasValue,"决定缺少店铺状态版本，请重新协商。");
            var disabled = decision.Measure == "停店";
            var changed = await s.Db.ExecuteAsync(new CommandDefinition("""
                UPDATE dbo.shop SET isdisabled=@disabled,disabledreason=@reason,statusrevision=statusrevision+1,
                    statuschangedonutc=CURRENT_TIMESTAMP,statuschangedby=@actor
                WHERE id=@id AND databaseprovisioningstatus<>1 AND statusrevision=@revision;
                """, new { id = decision.ShopId, disabled, reason = decision.Reason, actor = s.Actor.Id,revision=decision.TargetStatusRevision.GetValueOrDefault() }, s.Tx, cancellationToken: ct));
            CommunityCaptainRules.Require(changed == 1, "店铺状态已变化或正在初始化，尚未执行。请核对后重新协商。");
            await s.Db.ExecuteAsync(new CommandDefinition("""
                INSERT INTO dbo.shopruntimestateoutbox(shopid,databasename,isactive,revision)
                SELECT id,databasename,NOT isdisabled,statusrevision FROM dbo.shop
                WHERE id=@id AND databaseprovisioningstatus=2 AND nullif(databasename,'') IS NOT NULL
                ON CONFLICT(shopid) DO UPDATE SET isactive=excluded.isactive,revision=excluded.revision;
                """, new { id = decision.ShopId, disabled, reason = decision.Reason, actor = s.Actor.Id }, s.Tx, cancellationToken: ct));
            decision.ExecutionResult = disabled ? "店铺已停用，运行状态同步已排入队列。" : "店铺已恢复，运行状态同步已排入队列。";
        }
        else if (decision.Measure is "封号" or "解封")
        {
            var target = decision.CustomerId!.Value;
            CommunityCaptainRules.Require(target != s.Actor.Id && target != eShop.ServiceDefaults.SystemAdministrator.GetPersonGuid(configuration), "不能通过团长工作台修改系统管理员或自身账号。", 400);
            var execution = new eShop.ServiceDefaults.CommunityAccountExecution(s.Actor.Id,target,decision.Measure == "解封",decision.Reason,decision.Id,DateTimeOffset.UtcNow.AddMinutes(2).ToUnixTimeSeconds());
            var signature = execution.Sign(configuration);
            var authority = configuration["Identity:Url"]?.TrimEnd('/');
            CommunityCaptainRules.Require(signature is not null && !string.IsNullOrWhiteSpace(authority), "身份服务执行通道尚未配置，决定未标记为已执行。", 503);
            using var request = new HttpRequestMessage(HttpMethod.Put, authority + "/api/identity/internal/community-account-execution") { Content = JsonContent.Create(execution) };
            request.Headers.Add("X-Community-Execution", signature);
            using var response = await clients.CreateClient("CommunityAccountExecution").SendAsync(request, ct);
            CommunityCaptainRules.Require(response.IsSuccessStatusCode, "身份服务未确认执行结果，请重试；同一决定不会重复处理。", 503);
            using var result = await JsonDocument.ParseAsync(await response.Content.ReadAsStreamAsync(ct), cancellationToken: ct);
            CommunityCaptainRules.Require(result.RootElement.TryGetProperty("active", out var active) && active.GetBoolean() == execution.Active,
                "身份账号状态与决定不一致，请核查是否有后续处置，未覆盖当前状态。", 409);
            await s.Db.ExecuteAsync(new CommandDefinition("UPDATE dbo.person SET active=@active WHERE personguid=@target AND NOT deleted", new { target, active = execution.Active }, s.Tx, cancellationToken: ct));
            decision.ExecutionResult = execution.Active ? "身份账号已解封，平台人员状态已同步。" : "身份账号已封禁，旧会话已撤销，平台人员状态已同步。";
        }
        else if (decision.Measure == "退款裁定")
        {
            decision.ExecutionResult = "退款裁定已下达，等待财务核验原订单并按原支付渠道退款；尚未发生资金退款。";
            var finance = await s.Db.QueryAsync<Guid>(new CommandDefinition("""
                SELECT DISTINCT p.personguid FROM dbo.person p JOIN dbo.personroles pr ON pr.person_id=p.id
                JOIN dbo.customerrole r ON r.id=pr.customerrole_id WHERE p.active AND NOT p.deleted AND r.active
                AND r.systemname IN ('PlatformFinance','PlatformAdministrators','Administrators')
                """, transaction: s.Tx, cancellationToken: ct));
            foreach (var person in finance) await Message(s, person, "退款裁定待办理", $"{d.Name}；决定 {decision.Id}；原订单 {decision.OrderReference}；裁定金额 {decision.Amount:N2}。{decision.Reason}", ct);
        }
        else decision.ExecutionResult = "书面处罚决定已送达；未扣款，未附带停店或封号措施。";
        await Notify(s, d, decision.ShopId, decision.CustomerId, "小区事务处置决定",
            $"决定编号：{decision.Id}\n措施：{decision.Measure}\n依据：{decision.Reason}\n结果：{decision.ExecutionResult}\n如有异议，可向本小区团长提交申诉。", ct);
    }
}
