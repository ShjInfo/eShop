using Dapper;
using Npgsql;

namespace eShop.PlatformAdmin.API;

public sealed record MessageCardContact(string DisplayName,Guid PersonId,int? ShopId,Guid? DistrictId);

public sealed partial class PlatformAdminRepository
{
    private sealed record CardContactRow(string DisplayName,Guid PersonId,string? Subject);
    private static async Task<CardContactRow> ResolveMessageCardContactAsync(NpgsqlConnection db,NpgsqlTransaction tx,int? shop,Guid? district,CancellationToken ct)
    {
        if(shop.HasValue==district.HasValue)throw new ShopRegistrationException("请指定一个店铺或小区联系对象。",400);
        var row=shop.HasValue
            ? await db.QuerySingleOrDefaultAsync<CardContactRow>(new CommandDefinition("""
                SELECT s.Name || ' · 店主' DisplayName,p.PersonGuid PersonId,
                    COALESCE(NULLIF(s.OwnerSubject,''),(SELECT a.ApplicantSubject FROM dbo.ShopApplication a WHERE a.ShopId=s.Id AND a.Status=2 ORDER BY a.CreatedOnUtc DESC,a.Id DESC LIMIT 1)) Subject
                FROM dbo.Shop s JOIN dbo.Person p ON p.Id=s.OwnerId
                WHERE s.Id=@shop AND NOT s.IsDisabled AND s.DatabaseProvisioningStatus=2 AND p.Active AND NOT p.Deleted
                    AND (SELECT a.Status FROM dbo.ShopApplication a WHERE a.ShopId=s.Id ORDER BY a.CreatedOnUtc DESC,a.Id DESC LIMIT 1)=2
                FOR SHARE OF s,p
                """,new{shop},tx,cancellationToken:ct))
            : await db.QuerySingleOrDefaultAsync<CardContactRow>(new CommandDefinition("""
                SELECT (d.document->>'name') || ' · 小区团长' DisplayName,p.PersonGuid PersonId,NULL::text Subject
                FROM community.district d JOIN dbo.Person p ON p.PersonGuid::text=d.document->>'captainId'
                WHERE d.Id=@district AND COALESCE((d.document->>'active')::boolean,true) AND p.Active AND NOT p.Deleted
                FOR SHARE OF d,p
                """,new{district},tx,cancellationToken:ct));
        if(row is null||shop.HasValue&&string.IsNullOrWhiteSpace(row.Subject))throw new ShopRegistrationException("当前店主或团长暂时无法接收私信，请刷新卡片后重试。",409);
        return row;
    }
    public async Task<MessageCardContact> GetMessageCardContactAsync(int? shop,Guid? district,CancellationToken ct)
    {
        await using var db=new NpgsqlConnection(_connectionString);await db.OpenAsync(ct);await using var tx=await db.BeginTransactionAsync(ct);
        var row=await ResolveMessageCardContactAsync(db,tx,shop,district,ct);
        await tx.CommitAsync(ct);return new(row.DisplayName,row.PersonId,shop,district);
    }
}
