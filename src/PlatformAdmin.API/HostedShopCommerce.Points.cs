using Dapper;
using eShop.StoreCommerce;
namespace eShop.PlatformAdmin.API;
public sealed partial class HostedShopCommerce
{
    public async Task<StorePointsAccount> ReadMyPointsAsync(Guid person,CancellationToken ct)
    {
        await using var db=await OpenAsync(ct);
        var balance=await db.QuerySingleOrDefaultAsync<long?>(new CommandDefinition("SELECT dbo.member_point_available(Id) FROM dbo.MemberPointAccount WHERE PersonId=@person",new{person},cancellationToken:ct));
        return new(balance.HasValue,balance??0);
    }
}
