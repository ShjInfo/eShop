using Dapper;
using eShop.ShopCards;
using Npgsql;

namespace eShop.PlatformAdmin.API;

public sealed partial class PlatformAdminRepository
{
    internal async Task<ShopCardStyle> ReadCardStyleAsync(int id,CancellationToken ct)
    {
        await using var db=new NpgsqlConnection(_connectionString);
        return await db.QuerySingleOrDefaultAsync<ShopCardStyle>(new CommandDefinition("SELECT template_id TemplateId,revision Revision FROM dbo.shop_card_style WHERE shop_id=@id",new{id},cancellationToken:ct))??new();
    }
    internal async Task<ShopCardStyle> SaveCardStyleAsync(int id,ShopCardStyle input,Guid actor,CancellationToken ct)
    {
        if(!ShopCardTemplates.Contains(input.TemplateId)||input.Revision<0)throw new ShopRegistrationException("请选择平台提供的模板。",400);
        await using var db=new NpgsqlConnection(_connectionString);await db.OpenAsync(ct);await using var tx=await db.BeginTransactionAsync(ct);
        // The owner filter is checked before this transaction; recheck the live owner under row lock.
        var owner=await db.ExecuteScalarAsync<Guid?>(new CommandDefinition("SELECT p.personguid FROM dbo.shop s JOIN dbo.person p ON p.id=s.ownerid WHERE s.id=@id AND p.active AND NOT p.deleted FOR UPDATE OF s,p",new{id},tx,cancellationToken:ct));
        if(owner!=actor)throw new ShopRegistrationException("本店店主身份已变化，请刷新。",403);
        await db.ExecuteAsync(new CommandDefinition("INSERT INTO dbo.shop_card_style(shop_id) VALUES(@id) ON CONFLICT DO NOTHING",new{id},tx,cancellationToken:ct));
        var revision=await db.ExecuteScalarAsync<long?>(new CommandDefinition("UPDATE dbo.shop_card_style SET template_id=@TemplateId,revision=revision+1 WHERE shop_id=@id AND revision=@Revision RETURNING revision",new{id,input.TemplateId,input.Revision},tx,cancellationToken:ct));
        if(revision is null)throw new ShopRegistrationException("模板设置已更新，请刷新重试。",409);
        await db.ExecuteAsync(new CommandDefinition("INSERT INTO dbo.shop_card_style_audit(shop_id,template_id,revision,actor_id) VALUES(@id,@TemplateId,@revision,@actor)",new{id,input.TemplateId,revision,actor},tx,cancellationToken:ct));
        await tx.CommitAsync(ct);return new(input.TemplateId,revision.Value);
    }
    internal async Task<(string Id,DateTimeOffset? RefreshAt)> EffectiveCardStyleAsync(int id,CancellationToken ct,DateTimeOffset? at=null)
    {
        var selected=await ReadCardStyleAsync(id,ct);
        await using var db=new NpgsqlConnection(_connectionString);
        var district=await MapPromotionDistrictAsync(db,null,id,ct);
        var now=at??DateTimeOffset.UtcNow;
        if(district?.CardTheme is {} theme&&district.CaptainId.HasValue&&theme.StartsAt<=now&&now<theme.EndsAt&&ShopCardTemplates.Contains(theme.TemplateId)){
            var active=await db.ExecuteScalarAsync<bool>(new CommandDefinition("SELECT EXISTS(SELECT 1 FROM dbo.person WHERE personguid=@person AND active AND NOT deleted)",new{person=district.CaptainId},cancellationToken:ct));
            if(active)return(theme.TemplateId,theme.EndsAt);
        }
        var refresh=district?.CardTheme is {} planned&&planned.StartsAt>now?planned.StartsAt:(DateTimeOffset?)null;
        return(ShopCardTemplates.Contains(selected.TemplateId)?selected.TemplateId:"plain-white",refresh);
    }
}
