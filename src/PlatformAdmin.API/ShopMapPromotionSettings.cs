using System.Text.Json;
using Dapper;
using eShop.Community;
using Npgsql;

namespace eShop.PlatformAdmin.API;

public sealed record ShopMapPromotionSettings(bool Enabled, int ProductId, string Title, string Description,
    DateTimeOffset StartsAt, DateTimeOffset EndsAt, long Revision = 0, int DisplayDays = 3, int IntervalDays = 15, DateTimeOffset? NextStartAfter = null,
    bool Suppressed = false,string? SupervisionReason = null)
{
    public static ShopMapPromotionSettings Empty => new(false,0,"","",DateTimeOffset.UtcNow,DateTimeOffset.UtcNow.AddDays(3));
    public bool ActiveAt(DateTimeOffset now) => Enabled && !Suppressed && StartsAt <= now && now < EndsAt;
    public ShopMapPromotionSettings Validate(DateTimeOffset now)
    {
        var title=Title?.Trim()??""; var description=Description?.Trim()??"";
        if (Revision < 0 || title.Length > 20 || description.Length > 120 || title.Any(char.IsControl) || description.Any(char.IsControl)
            || title.Contains('<') || title.Contains('>') || description.Contains('<') || description.Contains('>'))
            throw new ShopRegistrationException("标题最多20字，说明最多120字；仅支持单行纯文本，不支持HTML。",400);
        if (Enabled && (ProductId<=0 || title.Length==0 || StartsAt>DateTimeOffset.MaxValue.AddDays(-30)))
            throw new ShopRegistrationException("请选择促销商品、填写标题及有效的开始时间；展示期限由本小区规则决定。",400);
        var starts=StartsAt.ToUniversalTime();
        // PostgreSQL timestamps use microseconds; normalize before both equality and strict interval checks.
        starts=starts.AddTicks(-(starts.Ticks%10));
        return this with {Title=title,Description=description,StartsAt=starts,EndsAt=EndsAt.ToUniversalTime()};
    }
}

public sealed partial class PlatformAdminRepository
{
    internal static DateTimeOffset MapPromotionNextStartAfter(DateTimeOffset previousEnd,int previousInterval,int currentInterval)=>
        previousEnd.AddDays(Math.Max(previousInterval,currentInterval));
    internal async Task<ShopMapPromotionSettings> ReadMapPromotionSettingsAsync(int id,CancellationToken ct)
    {
        await using var db=new NpgsqlConnection(_connectionString);
        var text=await db.QuerySingleOrDefaultAsync<string>(new CommandDefinition("SELECT document::text FROM dbo.shop_map_promotion WHERE shop_id=@id",new{id},cancellationToken:ct));
        var settings=text is null ? ShopMapPromotionSettings.Empty : JsonSerializer.Deserialize<ShopMapPromotionSettings>(text)!;
        var district=await MapPromotionDistrictAsync(db,null,id,ct);
        var policy=district?.MapPromotionPolicy??new CommunityMapPromotionPolicy();
        var slot=await db.QuerySingleOrDefaultAsync<PromotionSlot>(new CommandDefinition("SELECT starts_at StartsAt,ends_at EndsAt,interval_days IntervalDays FROM dbo.shop_map_promotion_slot WHERE shop_id=@id ORDER BY ends_at DESC LIMIT 1",new{id},cancellationToken:ct));
        var supervision=await db.QuerySingleOrDefaultAsync<PromotionSupervision>(new CommandDefinition("SELECT suppressed,reason FROM dbo.shop_map_promotion_moderation WHERE shop_id=@id",new{id},cancellationToken:ct));
        return settings with{DisplayDays=policy.DisplayDays,IntervalDays=policy.IntervalDays,NextStartAfter=slot is null?null:MapPromotionNextStartAfter(slot.EndsAt,slot.IntervalDays,policy.IntervalDays),Suppressed=supervision?.Suppressed??false,SupervisionReason=supervision?.Reason};
    }
    private sealed record PromotionSlot(DateTime StartsAt,DateTime EndsAt,int IntervalDays);
    private sealed record PromotionSupervision(bool Suppressed,string Reason);
    private static async Task<CommunityDistrict?> MapPromotionDistrictAsync(NpgsqlConnection db,NpgsqlTransaction? tx,int id,CancellationToken ct)
    {
        var documents=(await db.QueryAsync<string>(new CommandDefinition("SELECT document::text FROM community.district WHERE document->'shops' @> jsonb_build_array(@id) AND COALESCE((document->>'active')::boolean,true)",new{id},tx,cancellationToken:ct))).ToArray();
        if(documents.Length>1)throw new ShopRegistrationException("店铺小区归属不唯一，请联系平台核对。",409);
        return documents.Length==0?null:JsonSerializer.Deserialize<CommunityDistrict>(documents[0],new JsonSerializerOptions(JsonSerializerDefaults.Web));
    }
    internal async Task<ShopMapPromotionSettings> SaveMapPromotionSettingsAsync(int id,ShopMapPromotionSettings input,Guid owner,string actor,HostedShopRuntime runtime,CancellationToken ct)
    {
        input=input.Validate(DateTimeOffset.UtcNow);
        await using var db=new NpgsqlConnection(_connectionString); await db.OpenAsync(ct); await using var tx=await db.BeginTransactionAsync(ct);
        // Same lock as district policy, captain appointment and shop territory changes.
        await db.ExecuteAsync(new CommandDefinition("SELECT pg_advisory_xact_lock(751028914)",transaction:tx,cancellationToken:ct));
        var allowed=await db.QuerySingleOrDefaultAsync<bool?>(new CommandDefinition("""
            SELECT NOT s.IsDisabled AND s.DatabaseProvisioningStatus=2 AND p.Active AND NOT p.Deleted AND p.PersonGuid=@owner
            FROM dbo.Shop s JOIN dbo.Person p ON p.Id=s.OwnerId WHERE s.Id=@id FOR UPDATE OF s,p
            """,new{id,owner},tx,cancellationToken:ct));
        if(allowed!=true)throw new ShopRegistrationException("无权配置本店街图促销。",403);
        var revision=await db.ExecuteScalarAsync<long?>(new CommandDefinition("SELECT revision FROM dbo.shop_map_promotion WHERE shop_id=@id",new{id},tx,cancellationToken:ct))??0;
        if(revision!=input.Revision)throw new ShopRegistrationException("街图促销配置已变更，请重新加载后编辑。",409);
        var district=await MapPromotionDistrictAsync(db,tx,id,ct);
        var policy=district?.MapPromotionPolicy??new CommunityMapPromotionPolicy();
        var slot=await db.QuerySingleOrDefaultAsync<PromotionSlot>(new CommandDefinition("SELECT starts_at StartsAt,ends_at EndsAt,interval_days IntervalDays FROM dbo.shop_map_promotion_slot WHERE shop_id=@id ORDER BY ends_at DESC LIMIT 1",new{id},tx,cancellationToken:ct));
        var starts=input.StartsAt;var ends=starts.AddDays(policy.DisplayDays);
        if(input.Enabled)
        {
            if(slot is not null&&slot.StartsAt==starts)
            {ends=slot.EndsAt;if(ends<=DateTimeOffset.UtcNow)throw new ShopRegistrationException("本次展示已结束，请按小区间隔规则设置下一次开始时间。",409);}
            else
            {
                if(starts<DateTimeOffset.UtcNow.AddMinutes(-1))throw new ShopRegistrationException("新的展示不能设置为过去时间。",400);
                if(slot is not null&&starts<=MapPromotionNextStartAfter(slot.EndsAt,slot.IntervalDays,policy.IntervalDays))
                    throw new ShopRegistrationException($"下次展示须在上次结束后间隔超过{Math.Max(slot.IntervalDays,policy.IntervalDays)}天；关闭、换商品或换小区不会清除历史间隔。",409);
            }
            var product=(await(await runtime.OpenAsync(id,ct)).ReadMapPromotionProductsAsync(input.ProductId,ct)).SingleOrDefault();
            if(product is null||starts<product.StartsAt||ends>product.EndsAt)throw new ShopRegistrationException("请先设置覆盖整个展示期限的本店商品优惠，且商品须已发布。",400);
            if(slot is null||slot.StartsAt!=starts)
                await db.ExecuteAsync(new CommandDefinition("INSERT INTO dbo.shop_map_promotion_slot(shop_id,starts_at,ends_at,interval_days,district_id,policy_version) VALUES(@id,@starts,@ends,@interval,@districtId,@version)",new{id,starts,ends,interval=policy.IntervalDays,districtId=district?.Id,version=district?.Version??0},tx,cancellationToken:ct));
        }
        var saved=input with{StartsAt=starts,EndsAt=ends,Revision=revision+1,DisplayDays=policy.DisplayDays,IntervalDays=policy.IntervalDays,NextStartAfter=null}; var document=JsonSerializer.Serialize(saved);
        await db.ExecuteAsync(new CommandDefinition("""
            INSERT INTO dbo.shop_map_promotion(shop_id,document,revision,updated_by) VALUES(@id,CAST(@document AS jsonb),@Revision,@actor)
            ON CONFLICT(shop_id) DO UPDATE SET document=excluded.document,revision=excluded.revision,updated_by=excluded.updated_by,updated_on_utc=now();
            INSERT INTO dbo.shop_map_promotion_audit(shop_id,revision,document,actor) VALUES(@id,@Revision,CAST(@document AS jsonb),@actor);
            """,new{id,document,saved.Revision,actor},tx,cancellationToken:ct));
        await tx.CommitAsync(ct); return saved;
    }
}
