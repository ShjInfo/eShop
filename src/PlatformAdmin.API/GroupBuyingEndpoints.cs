using Dapper;
using Npgsql;

namespace eShop.PlatformAdmin.API;

internal static class GroupBuyingEndpoints
{
    internal sealed record ClusterInput(string Name, string HubType, int? HubShopId, string Captain, double Latitude, double Longitude);
    internal sealed record MemberInput(int? ShopId, string Subject, string Role);
    internal sealed record CampaignInput(string Category, long SupplierId, DateTimeOffset OpenAt,
        DateTimeOffset CutoffAt, DateTimeOffset DeliveryAt, decimal ReferencePrice, decimal FeeRate, Tier[] Tiers);
    internal sealed record Tier(decimal MinQty, decimal UnitPrice);
    internal sealed record ActionInput(string Action, int? ShopId, decimal Qty, decimal Loss,
        string? Reference, string? Note, long? QuoteId, DateTimeOffset? ValidUntil);
    private sealed record Campaign(long Id, long ClusterId, int Status, DateTime OpenAt, DateTime CutoffAt,
        long SupplierId, string Captain);
    private sealed record Membership(string Role, int? ShopId);

    internal static void MapGroupBuying(this WebApplication app)
    {
        var routes = app.MapGroup("/api/group-buying").RequireAuthorization();
        MapCommands(routes);
        MapCommands(app.MapGroup("/group-buying/commands").RequireAuthorization());
        routes.MapGet("/clusters/{clusterId:long}/campaigns", ListAsync);
        routes.MapGet("/campaigns/{id:long}/reconciliation", ReconcileAsync);
        routes.MapGet("/campaigns/{id:long}/quotes", QuotesAsync);
        app.MapGet("/api/group-buying/public/ledger", LedgerAsync).RequireAuthorization();
        app.MapGroupBuyingPages();
    }

    private static void MapCommands(RouteGroupBuilder routes)
    {
        routes.MapPost("/clusters", CreateClusterAsync);
        routes.MapPut("/clusters/{clusterId:long}/members", AddMemberAsync);
        routes.MapPost("/clusters/{clusterId:long}/campaigns", CreateCampaignAsync);
        routes.MapPost("/campaigns/{id:long}/actions", ApplyAsync);
    }

    internal static string Subject(HttpContext context) =>
        context.User.FindFirst("sub")?.Value ?? context.User.FindFirst(System.Security.Claims.ClaimTypes.NameIdentifier)?.Value ?? "";
    private static bool Admin(HttpContext context) => context.User.IsInRole("PlatformAdministrators");
    private static bool Buyer(HttpContext context) => context.User.IsInRole("PlatformBuyers");
    private static bool Finance(HttpContext context) => context.User.IsInRole("PlatformProcurementFinance");
    private static IResult Conflict(string detail) => Results.Problem(detail, statusCode: 409);
    internal static NpgsqlConnection Open(IConfiguration config) => new(config.GetConnectionString("platformdb"));

    private static async Task<IResult> CreateClusterAsync(HttpContext context, IConfiguration config, ClusterInput input, CancellationToken ct)
    {
        if (!Admin(context)) return Results.Forbid();
        if (string.IsNullOrWhiteSpace(input.Name) || string.IsNullOrWhiteSpace(input.Captain) ||
            input.HubType is not ("shop" or "captain") || (input.HubType == "shop") != input.HubShopId.HasValue ||
            !double.IsFinite(input.Latitude) || !double.IsFinite(input.Longitude) ||
            Math.Abs(input.Latitude) > 90 || Math.Abs(input.Longitude) > 180)
            return Results.BadRequest();
        await using var db = Open(config);
        var id = await db.ExecuteScalarAsync<long>(new CommandDefinition("""
            INSERT INTO groupbuy.cluster(name,hub_type,hub_shop_id,captain,latitude,longitude)
            SELECT @Name,@HubType,@HubShopId,@Captain,@Latitude,@Longitude
            WHERE @HubShopId IS NULL OR EXISTS(SELECT 1 FROM dbo.shop WHERE id=@HubShopId) RETURNING id
            """, input, cancellationToken: ct));
        return id == 0 ? Results.BadRequest() : Results.Ok(new { id });
    }

    private static async Task<IResult> AddMemberAsync(HttpContext context, IConfiguration config, long clusterId, MemberInput input, CancellationToken ct)
    {
        if (!Admin(context)) return Results.Forbid();
        if (string.IsNullOrWhiteSpace(input.Subject) || input.Role is not ("member" or "leader" or "captain") ||
            (input.Role == "member") != input.ShopId.HasValue) return Results.BadRequest();
        await using var db = Open(config);
        await db.OpenAsync(ct);
        await using var tx = await db.BeginTransactionAsync(ct);
        var found = await db.ExecuteScalarAsync<long>(new CommandDefinition(
            "SELECT id FROM groupbuy.cluster WHERE id=@clusterId FOR UPDATE", new { clusterId }, tx, cancellationToken: ct));
        if (found == 0) return Results.NotFound();
        var changed = await db.ExecuteAsync(new CommandDefinition("""
            INSERT INTO groupbuy.member(cluster_id,subject,shop_id,role)
            SELECT c.id,@Subject,@ShopId,@Role FROM groupbuy.cluster c WHERE c.id=@clusterId
              AND (@Role<>'captain' OR c.captain=@Subject)
              AND (@Role<>'member' OR (
                (SELECT count(*) FROM groupbuy.member WHERE cluster_id=c.id AND role='member')<30
                AND EXISTS(SELECT 1 FROM dbo.shop s JOIN LATERAL (
                    SELECT latitude,longitude FROM dbo.shopapplication WHERE shopid=s.id AND status=2
                    ORDER BY createdonutc DESC,id DESC LIMIT 1) a ON true
                  WHERE s.id=@ShopId AND s.ownersubject=@Subject AND NOT s.isdisabled
                    AND a.latitude IS NOT NULL AND a.longitude IS NOT NULL
                    AND 6371000 * 2 * asin(sqrt(least(1,power(sin(radians(a.latitude-c.latitude)/2),2)
                         + cos(radians(c.latitude))*cos(radians(a.latitude))*power(sin(radians(a.longitude-c.longitude)/2),2))))<=3000)
              )) ON CONFLICT DO NOTHING
            """, new { clusterId, input.Subject, input.ShopId, input.Role }, tx, cancellationToken: ct));
        if (changed != 1) return Conflict("成员已存在、超出容量或距离限制，或店铺身份不匹配。");
        await tx.CommitAsync(ct);
        return Results.NoContent();
    }

    private static async Task<IResult> CreateCampaignAsync(HttpContext context, IConfiguration config, long clusterId, CampaignInput input, CancellationToken ct)
    {
        if (!Buyer(context)) return Results.Forbid();
        if (input.Category is not ("粮油" or "包材" or "酒水") || input.SupplierId <= 0 ||
            input.OpenAt >= input.CutoffAt || input.CutoffAt > input.DeliveryAt ||
            input.ReferencePrice <= 0 || input.FeeRate is < 0 or > .03m || input.Tiers is not {Length:>0} ||
            input.Tiers.Any(t => t.MinQty <= 0 || t.UnitPrice <= 0 || t.UnitPrice > input.ReferencePrice ||
                decimal.Round(t.MinQty,4)!=t.MinQty || decimal.Round(t.UnitPrice,2)!=t.UnitPrice) ||
            input.Tiers.Select(t => t.MinQty).Distinct().Count() != input.Tiers.Length ||
            !input.Tiers.OrderBy(t => t.MinQty).Select(t => t.UnitPrice).SequenceEqual(input.Tiers.Select(t => t.UnitPrice).OrderDescending()))
            return Results.BadRequest();
        await using var db = Open(config);
        await db.OpenAsync(ct);
        await using var tx = await db.BeginTransactionAsync(ct);
        var id = await db.ExecuteScalarAsync<long>(new CommandDefinition("""
            INSERT INTO groupbuy.campaign(cluster_id,category,supplier_id,open_at,cutoff_at,delivery_at,reference_price,fee_rate)
            SELECT id,@Category,@SupplierId,@OpenAt,@CutoffAt,@DeliveryAt,@ReferencePrice,@FeeRate
            FROM groupbuy.cluster WHERE id=@clusterId RETURNING id
            """, new { clusterId,input.Category,input.SupplierId,input.OpenAt,input.CutoffAt,input.DeliveryAt,input.ReferencePrice,input.FeeRate }, tx, cancellationToken: ct));
        if (id == 0) return Results.NotFound();
        foreach (var tier in input.Tiers)
            await db.ExecuteAsync(new CommandDefinition("INSERT INTO groupbuy.tier VALUES(@id,@MinQty,@UnitPrice)",
                new { id,tier.MinQty,tier.UnitPrice }, tx, cancellationToken: ct));
        await tx.CommitAsync(ct);
        return Results.Ok(new { id });
    }

    private static async Task<IResult> ApplyAsync(HttpContext context, IConfiguration config, long id, ActionInput input, CancellationToken ct)
    {
        var subject = Subject(context);
        await using var db = Open(config);
        await db.OpenAsync(ct);
        await using var tx = await db.BeginTransactionAsync(ct);
        var campaign = await db.QuerySingleOrDefaultAsync<Campaign>(new CommandDefinition("""
            SELECT a.id,a.cluster_id AS ClusterId,a.status,a.open_at AS OpenAt,a.cutoff_at AS CutoffAt,
                   a.supplier_id AS SupplierId,c.captain
            FROM groupbuy.campaign a JOIN groupbuy.cluster c ON c.id=a.cluster_id WHERE a.id=@id FOR UPDATE OF a
            """, new { id }, tx, cancellationToken: ct));
        if (campaign is null) return Results.NotFound();
        var member = await db.QuerySingleOrDefaultAsync<Membership>(new CommandDefinition("""
            SELECT m.role,m.shop_id AS ShopId FROM groupbuy.member m LEFT JOIN dbo.shop s ON s.id=m.shop_id
            WHERE m.cluster_id=@ClusterId AND m.subject=@subject
              AND (m.shop_id IS NULL OR (s.ownersubject=@subject AND NOT s.isdisabled))
            """, new { campaign.ClusterId,subject }, tx, cancellationToken: ct));
        var allowed = input.Action switch
        {
            "quote" or "open" or "close" or "ship" => Buyer(context),
            "review" => Buyer(context) || member?.Role == "leader",
            "commit" or "confirm" => member?.Role == "member" && (input.ShopId is null || input.ShopId == member.ShopId),
            "arrive" or "receive" => member?.Role == "captain" && campaign.Captain == subject,
            "payment" or "settle" or "publish" => Finance(context),
            "rollback" => Admin(context),
            _ => false
        };
        if (!allowed) return Results.Forbid();
        var shopId = member?.Role == "member" ? member.ShopId : input.ShopId;
        var args = new { id, shopId, subject, input.Qty, input.Loss, input.Reference,input.Note,input.QuoteId,
            input.ValidUntil, campaign.SupplierId,campaign.ClusterId };
        Task<int> Run(string sql) => db.ExecuteAsync(new CommandDefinition(sql,args,tx,cancellationToken:ct));
        Task<T?> Value<T>(string sql) => db.ExecuteScalarAsync<T>(new CommandDefinition(sql,args,tx,cancellationToken:ct));
        var status = campaign.Status;
        var next = status;
        string? notice = null;
        var now = DateTimeOffset.UtcNow;
        if (input.Qty < 0 || input.Loss < 0 || decimal.Round(input.Qty,4)!=input.Qty ||
            decimal.Round(input.Loss,4)!=input.Loss || input.Qty>1000000000 || input.Loss>1000000000)
            return Results.BadRequest();
        switch (input.Action)
        {
            case "quote" when status == 0 && input.Qty > 0 && decimal.Round(input.Qty,2)==input.Qty && input.ValidUntil > now:
                await Run("INSERT INTO groupbuy.quote(campaign_id,supplier_id,price,valid_until) VALUES(@id,@SupplierId,@Qty,@ValidUntil)");
                break;
            case "review" when status == 0 && input.Reference is "approve" or "reject":
                if (await Run("UPDATE groupbuy.quote SET review_status=CASE WHEN @Reference='approve' THEN 1 ELSE 2 END,review_note=@Note WHERE id=@QuoteId AND campaign_id=@id AND review_status=0 AND valid_until>now()") != 1)
                    return Conflict("报价不可审议。");
                break;
            case "open" when status == 0 && now.UtcDateTime >= campaign.OpenAt && now.UtcDateTime < campaign.CutoffAt:
                if (!await Value<bool>("SELECT (SELECT count(*) FROM groupbuy.member WHERE cluster_id=@ClusterId AND role='member') BETWEEN 20 AND 30 AND EXISTS(SELECT 1 FROM groupbuy.quote WHERE campaign_id=@id AND review_status=1 AND valid_until>= (SELECT cutoff_at FROM groupbuy.campaign WHERE id=@id))"))
                    return Conflict("成员数量或已批准报价不满足发布条件。");
                next = 1; notice = "活动发布"; break;
            case "commit" when status == 1 && now.UtcDateTime < campaign.CutoffAt && input.Qty > 0:
                await Run("INSERT INTO groupbuy.commitment(campaign_id,shop_id,qty) VALUES(@id,@shopId,@Qty) ON CONFLICT(campaign_id,shop_id) DO UPDATE SET qty=excluded.qty");
                await NotifyAsync(db,tx,campaign,"报名确认",subject,ct);
                break;
            case "close" when status == 1 && now.UtcDateTime >= campaign.CutoffAt:
                if (await Run("""
                    UPDATE groupbuy.commitment SET unit_price=(SELECT unit_price FROM groupbuy.tier
                    WHERE campaign_id=@id AND min_qty<=(SELECT sum(qty) FROM groupbuy.commitment WHERE campaign_id=@id)
                    ORDER BY min_qty DESC LIMIT 1) WHERE campaign_id=@id
                    """) == 0 || await Value<bool>("SELECT EXISTS(SELECT 1 FROM groupbuy.commitment WHERE campaign_id=@id AND unit_price IS NULL)"))
                    return Conflict("未达到起订量。");
                next = 2; notice = "截单"; break;
            case "ship" when status == 2: next = 3; break;
            case "receive" when status == 3:
                if (await Run("""
                    INSERT INTO groupbuy.receipt(campaign_id,shop_id,qty,loss)
                    SELECT campaign_id,shop_id,@Qty,@Loss FROM groupbuy.commitment WHERE campaign_id=@id
                      AND shop_id=@shopId AND qty=@Qty+@Loss
                    ON CONFLICT(campaign_id,shop_id) DO UPDATE SET qty=excluded.qty,loss=excluded.loss
                    """) != 1) return Conflict("实收加损耗必须等于该店承诺量。");
                break;
            case "arrive" when status == 3:
                if (await Value<bool>("SELECT EXISTS(SELECT 1 FROM groupbuy.commitment c WHERE campaign_id=@id AND NOT EXISTS(SELECT 1 FROM groupbuy.receipt r WHERE (r.campaign_id,r.shop_id)=(c.campaign_id,c.shop_id)))"))
                    return Conflict("仍有店铺未登记到货。");
                next = 4; notice = "到货"; break;
            case "confirm" when status == 4:
                if (await Run("UPDATE groupbuy.receipt SET confirmed_at=coalesce(confirmed_at,now()) WHERE campaign_id=@id AND shop_id=@shopId") != 1)
                    return Conflict("没有该店的收货单。");
                break;
            case "payment" when status == 4 && !string.IsNullOrWhiteSpace(input.Reference) && input.Qty > 0 && decimal.Round(input.Qty,2)==input.Qty:
                if (await Run("""
                    INSERT INTO groupbuy.payment SELECT @id,@shopId,@Reference,@Qty FROM groupbuy.receipt r
                    JOIN groupbuy.commitment c USING(campaign_id,shop_id)
                    WHERE r.campaign_id=@id AND r.shop_id=@shopId AND r.confirmed_at IS NOT NULL
                      AND @Qty+coalesce((SELECT sum(p.amount) FROM groupbuy.payment p WHERE p.campaign_id=@id AND p.shop_id=@shopId),0)
                        <=round(c.qty*c.unit_price,2)-round(r.loss*c.unit_price,2)
                    ON CONFLICT DO NOTHING
                    """) != 1 && !await Value<bool>("SELECT EXISTS(SELECT 1 FROM groupbuy.payment WHERE campaign_id=@id AND reference=@Reference AND shop_id=@shopId AND amount=@Qty)"))
                    return Conflict("收款超额、未确认收货或流水号冲突。");
                break;
            case "settle" when status == 4:
                if (await Value<bool>("SELECT EXISTS(SELECT 1 FROM groupbuy.receipt WHERE campaign_id=@id AND confirmed_at IS NULL)"))
                    return Conflict("尚有未确认收货的店铺。");
                await Run("""
                    INSERT INTO groupbuy.settlement
                    SELECT c.campaign_id,c.shop_id,round(c.qty*c.unit_price,2),round(r.loss*c.unit_price,2),p.paid,
                      round(c.qty*c.unit_price,2)-round(r.loss*c.unit_price,2)-p.paid,
                      round(r.qty*(a.reference_price-c.unit_price),2),round(r.qty*c.unit_price*a.fee_rate,2)
                    FROM groupbuy.commitment c JOIN groupbuy.receipt r USING(campaign_id,shop_id)
                    JOIN groupbuy.campaign a ON a.id=c.campaign_id
                    CROSS JOIN LATERAL (SELECT coalesce(sum(amount),0) AS paid FROM groupbuy.payment
                        WHERE campaign_id=c.campaign_id AND shop_id=c.shop_id) p WHERE c.campaign_id=@id
                    """);
                next = 5; notice = "分账完成"; break;
            case "publish" when status == 5: next = 6; break;
            case "rollback" when status is >= 1 and <= 3 && !string.IsNullOrWhiteSpace(input.Note):
                if (status == 1 && await Value<bool>("SELECT EXISTS(SELECT 1 FROM groupbuy.commitment WHERE campaign_id=@id)"))
                    return Conflict("已有承诺的活动不可退至草稿。");
                if (status == 3) await Run("DELETE FROM groupbuy.receipt WHERE campaign_id=@id");
                if (status == 2) await Run("UPDATE groupbuy.commitment SET unit_price=NULL WHERE campaign_id=@id");
                next = status - 1; break;
            default: return Conflict("当前状态或时间窗口不允许该操作。");
        }
        if (status != next)
        {
            await db.ExecuteAsync(new CommandDefinition("""
                UPDATE groupbuy.campaign SET status=@next,published_at=CASE WHEN @next=6 THEN now() ELSE published_at END WHERE id=@id;
                INSERT INTO groupbuy.audit(campaign_id,subject,from_status,to_status,reason) VALUES(@id,@subject,@status,@next,@Note)
                """, new { id,subject,status,next,input.Note }, tx, cancellationToken: ct));
            if (input.Action == "settle")
                await Run("SELECT platform_finance.post_groupbuy_fees(@id)");
        }
        if (notice is not null)
        {
            var financeRecipients = notice == "分账完成"
                ? await FinanceRecipientsAsync(context, config, ct)
                : [];
            if (financeRecipients is null)
                return Results.Problem("财务收件人暂不可用，请稍后重试分账。", statusCode: 503);
            await NotifyAsync(db,tx,campaign,notice,null,ct,financeRecipients);
        }
        await tx.CommitAsync(ct);
        return Results.Ok(new { id, status = next });
    }

    private static async Task<string[]?> FinanceRecipientsAsync(HttpContext context, IConfiguration config, CancellationToken ct)
    {
        var authority = config["Identity:Url"]?.TrimEnd('/');
        if (string.IsNullOrWhiteSpace(authority)) return null;
        var clients = context.RequestServices.GetRequiredService<IHttpClientFactory>();
        using var client = clients.CreateClient("PlatformMessageAccess");
        using var request = new HttpRequestMessage(HttpMethod.Get, authority + "/api/identity/account/messaging-access/procurement-finance");
        request.Headers.TryAddWithoutValidation("Authorization", context.Request.Headers.Authorization.ToString());
        try
        {
            using var response = await client.SendAsync(request, ct);
            return response.IsSuccessStatusCode ? await response.Content.ReadFromJsonAsync<string[]>(ct) : null;
        }
        catch (HttpRequestException) { return null; }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested) { return null; }
    }

    private static Task NotifyAsync(NpgsqlConnection db,NpgsqlTransaction tx,Campaign campaign,string kind,string? recipient,CancellationToken ct,
        string[]? financeRecipients = null)
        => db.ExecuteAsync(new CommandDefinition("""
            WITH recipients AS (
                SELECT subject FROM groupbuy.member WHERE cluster_id=@ClusterId AND (@recipient IS NULL OR subject=@recipient)
                UNION SELECT @recipient WHERE @recipient IS NOT NULL
                UNION SELECT unnest(@financeRecipients::text[])
            ), added AS (
                INSERT INTO groupbuy.notice(campaign_id,kind,audience,body)
                SELECT @Id,@kind,subject,'集采活动 #' || @Id || '：' || @kind FROM recipients
                ON CONFLICT DO NOTHING RETURNING audience,body
            ), messages AS (SELECT gen_random_uuid() AS id,audience,body FROM added)
            INSERT INTO dbo.PlatformPrivateMessage(Id,ThreadId,FromSubject,FromName,ToSubject,Subject,Text)
            SELECT id,id,'group-buying','平台集采',audience,@kind,body FROM messages
            """, new { campaign.Id,campaign.ClusterId,kind,recipient,financeRecipients=financeRecipients ?? [] },tx,cancellationToken:ct));

    private static async Task<IResult> ListAsync(HttpContext context,IConfiguration config,long clusterId,CancellationToken ct)
    {
        await using var db = Open(config);
        var subject = Subject(context);
        var privileged = Admin(context) || Buyer(context) || Finance(context);
        if (!privileged && !await db.ExecuteScalarAsync<bool>(new CommandDefinition(
            "SELECT EXISTS(SELECT 1 FROM groupbuy.member WHERE cluster_id=@clusterId AND subject=@subject)",
            new {clusterId,subject},cancellationToken:ct))) return Results.Forbid();
        return Results.Ok(await db.QueryAsync(new CommandDefinition("""
            SELECT a.id,a.category,a.status,a.open_at,a.cutoff_at,a.delivery_at,
              coalesce(t.qty,0) total_quantity,p.unit_price
            FROM groupbuy.campaign a
            LEFT JOIN LATERAL (SELECT sum(qty) qty FROM groupbuy.commitment WHERE campaign_id=a.id) t ON true
            LEFT JOIN LATERAL (SELECT unit_price FROM groupbuy.tier WHERE campaign_id=a.id AND min_qty<=t.qty ORDER BY min_qty DESC LIMIT 1) p ON true
            WHERE cluster_id=@clusterId AND (status<>0 OR @privileged) ORDER BY a.id DESC
            """,new {clusterId,privileged},cancellationToken:ct)));
    }

    private static async Task<IResult> ReconcileAsync(HttpContext context,IConfiguration config,long id,CancellationToken ct)
    {
        await using var db = Open(config);
        var subject = Subject(context);
        var privileged = Admin(context) || Finance(context);
        var shopId = await db.ExecuteScalarAsync<int?>(new CommandDefinition("""
            SELECT m.shop_id FROM groupbuy.member m JOIN groupbuy.campaign c ON c.cluster_id=m.cluster_id
              JOIN dbo.shop s ON s.id=m.shop_id AND s.ownersubject=m.subject AND NOT s.isdisabled
            WHERE c.id=@id AND m.subject=@subject AND m.role='member'
            """,new {id,subject},cancellationToken:ct));
        if (!privileged && shopId is null) return Results.Forbid();
        return Results.Ok(await db.QueryAsync(new CommandDefinition("""
            SELECT s.*,c.qty AS ordered_quantity,c.unit_price,r.qty AS received_quantity,r.loss
            FROM groupbuy.settlement s JOIN groupbuy.commitment c USING(campaign_id,shop_id)
              JOIN groupbuy.receipt r USING(campaign_id,shop_id)
            WHERE s.campaign_id=@id AND (@privileged OR s.shop_id=@shopId) ORDER BY s.shop_id
            """,new {id,privileged,shopId},cancellationToken:ct)));
    }

    private static async Task<IResult> QuotesAsync(HttpContext context,IConfiguration config,long id,CancellationToken ct)
    {
        await using var db = Open(config);
        var subject = Subject(context);
        if (!Admin(context) && !Buyer(context) && !await db.ExecuteScalarAsync<bool>(new CommandDefinition("""
            SELECT EXISTS(SELECT 1 FROM groupbuy.member m JOIN groupbuy.campaign c ON c.cluster_id=m.cluster_id
                   WHERE c.id=@id AND m.subject=@subject AND m.role='leader')
            """, new {id,subject},cancellationToken:ct))) return Results.Forbid();
        return Results.Ok(await db.QueryAsync(new CommandDefinition("""
            SELECT id,supplier_id,price,valid_until,review_status,review_note FROM groupbuy.quote
            WHERE campaign_id=@id ORDER BY id
            """,new {id},cancellationToken:ct)));
    }

    internal static async Task<IResult> LedgerAsync(HttpContext context,IConfiguration config,long clusterId,string month,CancellationToken ct)
    {
        if (!GovernanceAccess.Registered(context.User)) return Results.Forbid();
        await using var accessDb=Open(config);
        if (!await GovernanceAccess.CanReadAsync(context.User,accessDb,null,ledger:true,ct)) return Results.Forbid();
        if (!DateOnly.TryParseExact(month+"-01","yyyy-MM-dd",System.Globalization.CultureInfo.InvariantCulture,
            System.Globalization.DateTimeStyles.None,out var period)) return Results.BadRequest();
        await using var db = Open(config);
        return Results.Ok(await db.QuerySingleAsync(new CommandDefinition("""
            SELECT coalesce(sum(s.order_amount-s.loss_amount),0) procurement,
                   coalesce(sum(s.savings),0) savings,coalesce(sum(s.fee),0) platform_fee
            FROM groupbuy.settlement s JOIN groupbuy.campaign a ON a.id=s.campaign_id
            WHERE a.cluster_id=@clusterId AND a.status=6
            AND (a.published_at AT TIME ZONE 'Asia/Shanghai')::date >= @period
            AND (a.published_at AT TIME ZONE 'Asia/Shanghai')::date < (@period + interval '1 month')
            """,new {clusterId,period},cancellationToken:ct)));
    }
}
