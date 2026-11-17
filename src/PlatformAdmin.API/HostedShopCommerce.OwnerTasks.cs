using Dapper;
using eShop.Shop.API;
using eShop.StoreCommerce;
using Npgsql;

namespace eShop.PlatformAdmin.API;

public sealed partial class HostedShopCommerce
{
    public async Task<StoreOwnerTask[]> OwnerTasksAsync(CancellationToken ct)
    {
        await using var db=await OpenAsync(ct);
        var rows=await db.QueryAsync<OwnerTaskRow>(new CommandDefinition("""
            SELECT t.Code,t.Name,t.Kind,t.Threshold,t.Period,c.Code CouponCode,t.Enabled,
                count(g.GrantKey) Issued,count(g.UsedOrderId) Used,
                count(g.GrantKey) FILTER (WHERE g.UsedOrderId IS NULL AND r.ExpiresOnUtc<=statement_timestamp()) Expired
            FROM dbo.ShopTask t JOIN dbo.ShopCoupon c ON c.Id=t.CouponId
            JOIN dbo.ShopCouponClaimRule r ON r.CouponId=c.Id
            LEFT JOIN dbo.ShopCouponGrant g ON g.SourceTaskId=t.Id
            GROUP BY t.Id,c.Id,r.ExpiresOnUtc ORDER BY t.Id DESC
            """,cancellationToken:ct));
        return rows.Select(r=>new StoreOwnerTask(new(r.Code,r.Name,r.Kind,r.Threshold,r.Period,r.CouponCode,r.Enabled),r.Issued,r.Used,r.Expired)).ToArray();
    }

    public async Task<StoreOwnerCoupon[]> OwnerCouponTemplatesAsync(CancellationToken ct)
    {
        await using var db=await OpenAsync(ct);
        var rows=await db.QueryAsync<OwnerCouponRow>(new CommandDefinition("""
            SELECT c.Code,c.Name,c.IsPercentage,c.Discount,r.MinimumAmount,r.MinimumUnits,r.ClaimLimit,r.TotalLimit,
                COALESCE(array_to_string(r.ProductIds,','),'') Products,COALESCE(array_to_string(r.CategoryIds,','),'') Categories,
                r.StartsOnUtc,r.ExpiresOnUtc,r.IssuanceEnabled,r.Stackable,r.IssuedCount::bigint Issued,count(g.UsedOrderId) Used,
                count(g.GrantKey) FILTER (WHERE g.UsedOrderId IS NULL AND r.ExpiresOnUtc<=statement_timestamp()) Expired
            FROM dbo.ShopCoupon c JOIN dbo.ShopCouponClaimRule r ON r.CouponId=c.Id
            LEFT JOIN dbo.ShopCouponGrant g ON g.CouponId=c.Id GROUP BY c.Id,r.CouponId ORDER BY c.Id DESC
            """,cancellationToken:ct));
        return rows.Select(r=>new StoreOwnerCoupon(new(r.Code,r.Name,r.IsPercentage,r.Discount,r.MinimumAmount,r.MinimumUnits,
            r.ClaimLimit,r.TotalLimit,r.Products,r.Categories,r.StartsOnUtc,r.ExpiresOnUtc,r.IssuanceEnabled,r.Stackable),
            r.Issued,r.Used,r.Expired)).ToArray();
    }

    public async Task<long> SaveCouponTemplateAsync(string? existing,StoreCouponTemplate input,CancellationToken ct)
    {
        var code=input.Code?.Trim().ToUpperInvariant();
        var name=input.Name?.Trim();
        if (string.IsNullOrWhiteSpace(code)||code.Length>40||code.StartsWith("G-",StringComparison.Ordinal)||
            !code.All(ch=>char.IsAsciiLetterOrDigit(ch)||ch=='-')||string.IsNullOrWhiteSpace(name)||name.Length>100||
            input.Discount<=0||!CouponMoney(input.Discount)||(input.IsPercentage&&input.Discount>100)||
            !CouponMoney(input.MinimumAmount)||input.MinimumUnits<=0||input.ClaimLimit is <1 or >100||
            input.TotalLimit<0||input.StartsOnUtc==default||input.ExpiresOnUtc<=input.StartsOnUtc||
            (existing is not null&&!string.Equals(code,existing,StringComparison.OrdinalIgnoreCase)))
            throw new ShopRegistrationException("券模板编码、金额、门槛、限额或有效期不正确。",400);
        var products=CouponIds(input.Products,long.MaxValue);
        var categories=CouponIds(input.Categories,int.MaxValue).Select(id=>(int)id).ToArray();
        await using var db=await OpenAsync(ct);
        await using var tx=await db.BeginTransactionAsync(ct);
        ShopOperationGate.EnsureInventoryEnabled(await ShopOperationGate.EnsureWritableAsync(db,tx,ct));
        long id;
        if(existing is null)
        {
            id=await db.ExecuteScalarAsync<long?>(new CommandDefinition("""
                INSERT INTO dbo.ShopCoupon(Code,Name,IsPercentage,Discount,Enabled)
                VALUES(@code,@name,@IsPercentage,@Discount,true) ON CONFLICT(Code) DO NOTHING RETURNING Id
                """,new {code,name,input.IsPercentage,input.Discount},tx,cancellationToken:ct))
                ??throw new ShopRegistrationException("券模板编码已存在。",409);
            await db.ExecuteAsync(new CommandDefinition("""
                INSERT INTO dbo.ShopCouponClaimRule(CouponId,ProductIds,CategoryIds,MinimumAmount,MinimumUnits,ClaimLimit,
                    TotalLimit,StartsOnUtc,ExpiresOnUtc,IssuanceEnabled,Stackable)
                VALUES(@id,@products,@categories,@MinimumAmount,@MinimumUnits,@ClaimLimit,@TotalLimit,@starts,@expires,@IssuanceEnabled,@Stackable)
                """,Arguments(id),tx,cancellationToken:ct));
        }
        else
        {
            id=await db.ExecuteScalarAsync<long?>(new CommandDefinition("""
                SELECT c.Id FROM dbo.ShopCoupon c JOIN dbo.ShopCouponClaimRule r ON r.CouponId=c.Id WHERE c.Code=@code
                FOR UPDATE OF r,c
                """,new {code},tx,cancellationToken:ct))??throw new ShopRegistrationException("券模板不存在。",404);
            if(await db.ExecuteAsync(new CommandDefinition("""
                UPDATE dbo.ShopCouponClaimRule r SET ProductIds=@products,CategoryIds=@categories,MinimumAmount=@MinimumAmount,
                    MinimumUnits=@MinimumUnits,ClaimLimit=@ClaimLimit,TotalLimit=@TotalLimit,StartsOnUtc=@starts,
                    ExpiresOnUtc=@expires,IssuanceEnabled=@IssuanceEnabled,Stackable=@Stackable
                FROM dbo.ShopCoupon c WHERE r.CouponId=@id AND c.Id=r.CouponId
                    AND (@TotalLimit=0 OR @TotalLimit>=r.IssuedCount)
                    AND (r.IssuedCount=0 OR (r.ProductIds=@products AND r.CategoryIds=@categories
                        AND r.MinimumAmount=@MinimumAmount AND r.MinimumUnits=@MinimumUnits AND r.StartsOnUtc=@starts
                        AND r.ExpiresOnUtc=@expires AND r.Stackable=@Stackable AND c.IsPercentage=@IsPercentage AND c.Discount=@Discount))
                """,Arguments(id),tx,cancellationToken:ct))==0)
                throw new ShopRegistrationException("已发券模板只能修改名称、限额及发放状态，总量不得低于已发数。",409);
            await db.ExecuteAsync(new CommandDefinition("""
                UPDATE dbo.ShopCoupon SET Name=@name,IsPercentage=@IsPercentage,Discount=@Discount WHERE Id=@id
                """,new {id,name,input.IsPercentage,input.Discount},tx,cancellationToken:ct));
        }
        await tx.CommitAsync(ct);
        return id;

        object Arguments(long couponId)=>new {id=couponId,products,categories,input.MinimumAmount,input.MinimumUnits,
            input.ClaimLimit,input.TotalLimit,starts=input.StartsOnUtc.UtcDateTime,expires=input.ExpiresOnUtc.UtcDateTime,
            input.IssuanceEnabled,input.Stackable,input.IsPercentage,input.Discount};
    }

    private static bool CouponMoney(decimal value)=>value is >=0 and <100_000_000_000_000m && decimal.Round(value,4)==value;

    private static long[] CouponIds(string? raw,long max)
    {
        var values=(raw??"").Split([',','，',' '],StringSplitOptions.RemoveEmptyEntries|StringSplitOptions.TrimEntries);
        if(values.Length>100)throw new ShopRegistrationException("商品或分类编号最多 100 项。",400);
        var result=new List<long>(values.Length);
        foreach(var value in values)
        {
            if(!long.TryParse(value,out var id)||id<=0||id>max)throw new ShopRegistrationException("商品或分类编号无效。",400);
            result.Add(id);
        }
        return result.Distinct().ToArray();
    }

    private sealed record OwnerTaskRow(string Code,string Name,string Kind,decimal Threshold,string Period,string CouponCode,
        bool Enabled,long Issued,long Used,long Expired);
    private sealed record OwnerCouponRow(string Code,string Name,bool IsPercentage,decimal Discount,decimal MinimumAmount,
        int MinimumUnits,int ClaimLimit,int TotalLimit,string Products,string Categories,DateTime StartsOnUtc,DateTime ExpiresOnUtc,
        bool IssuanceEnabled,bool Stackable,long Issued,long Used,long Expired);
}
