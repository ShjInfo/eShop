using System.Data;
using System.Text.RegularExpressions;
using Dapper;
using Npgsql;
using eShop.CurrencyDisplay;
using eShop.ServiceDefaults;
using Microsoft.AspNetCore.Authorization;

namespace eShop.PlatformAdmin.API;

public sealed partial class PlatformAdminRepository
{
    private static async Task<CurrencyDisplayConfiguration> ReadCurrenciesAsync(NpgsqlConnection db,NpgsqlTransaction tx,CancellationToken ct)
    {
        var setting=await db.QuerySingleAsync<CurrencySettingsRow>(new CommandDefinition("SELECT Revision,PlatformCurrency FROM dbo.CurrencyDisplaySettings WHERE Id=1",transaction:tx,cancellationToken:ct));
        var rows=(await db.QueryAsync<DisplayCurrency>(new CommandDefinition("SELECT Code,Name,Symbol,Rate,DecimalPlaces,Enabled FROM dbo.DisplayCurrencyDefinition ORDER BY Code",transaction:tx,cancellationToken:ct))).AsList();
        return new(setting.Revision,"CNY",setting.PlatformCurrency,rows);
    }
    public async Task<CurrencyDisplayConfiguration> GetCurrencyDisplayAsync(CancellationToken ct)
    {
        await using var db=new NpgsqlConnection(_connectionString);await db.OpenAsync(ct);
        await using var tx=await db.BeginTransactionAsync(IsolationLevel.RepeatableRead,ct);
        var result=await ReadCurrenciesAsync(db,tx,ct);await tx.CommitAsync(ct);return result;
    }
    public async Task<CurrencyDisplayConfiguration> SaveCurrencyDisplayAsync(SaveCurrencyDisplay request,CancellationToken ct)
    {
        if(request.Currencies is null||request.Currencies.Count is <1 or >100)throw new ShopRegistrationException("请配置 1 至 100 个币种。",400);
        var codes=new HashSet<string>(StringComparer.Ordinal);
        foreach(var row in request.Currencies)
        {
            if(row is null||row.Code is null||row.Code.Length!=3||!Regex.IsMatch(row.Code,"^[A-Z]{3}$")||!codes.Add(row.Code)
                ||string.IsNullOrWhiteSpace(row.Name)||row.Name.Length>100||string.IsNullOrWhiteSpace(row.Symbol)||row.Symbol.Length>16
                ||row.Rate<0||row.Enabled&&row.Rate==0||row.Rate>100000000||decimal.Round(row.Rate,8)!=row.Rate||row.DecimalPlaces is <0 or >4)
                throw new ShopRegistrationException("币种代码须为三个大写字母且不可重复；名称、符号必填，启用币种的汇率须大于零且最多八位小数，显示小数位为 0 至 4。",400);
        }
        if(!request.Currencies.Any(x=>x.Code=="CNY"&&x.Enabled&&x.Rate==1))throw new ShopRegistrationException("基准币种 CNY 必须启用，汇率固定为 1。",400);
        if(!request.Currencies.Any(x=>x.Code==request.PlatformCurrency&&x.Enabled))throw new ShopRegistrationException("平台显示币种必须是已启用的币种。",400);
        await using var db=new NpgsqlConnection(_connectionString);await db.OpenAsync(ct);await using var tx=await db.BeginTransactionAsync(ct);
        var revision=await db.ExecuteScalarAsync<long>(new CommandDefinition("SELECT Revision FROM dbo.CurrencyDisplaySettings WHERE Id=1 FOR UPDATE",transaction:tx,cancellationToken:ct));
        if(revision!=request.Revision)throw new ShopRegistrationException("货币配置已被修改，请刷新后再保存。",409);
        var enabled=request.Currencies.Where(x=>x.Enabled).Select(x=>x.Code).ToArray();
        if(await db.ExecuteScalarAsync<bool>(new CommandDefinition("SELECT EXISTS(SELECT 1 FROM dbo.ShopDisplayCurrency WHERE NOT(CurrencyCode=ANY(@enabled)))",new{enabled},tx,cancellationToken:ct)))
            throw new ShopRegistrationException("币种仍被店铺使用，不能删除或停用。请先更换相关店铺的显示币种。",409);
        foreach(var row in request.Currencies)await db.ExecuteAsync(new CommandDefinition("""
            INSERT INTO dbo.DisplayCurrencyDefinition(Code,Name,Symbol,Rate,DecimalPlaces,Enabled) VALUES(@Code,@Name,@Symbol,@Rate,@DecimalPlaces,@Enabled)
            ON CONFLICT(Code) DO UPDATE SET Name=EXCLUDED.Name,Symbol=EXCLUDED.Symbol,Rate=EXCLUDED.Rate,DecimalPlaces=EXCLUDED.DecimalPlaces,Enabled=EXCLUDED.Enabled;
            """,row,tx,cancellationToken:ct));
        await db.ExecuteAsync(new CommandDefinition("""
            UPDATE dbo.CurrencyDisplaySettings SET PlatformCurrency=@PlatformCurrency,Revision=Revision+1 WHERE Id=1;
            DELETE FROM dbo.DisplayCurrencyDefinition WHERE NOT(Code=ANY(@codes));
            """,new{request.PlatformCurrency,codes=codes.ToArray()},tx,cancellationToken:ct));
        var result=await ReadCurrenciesAsync(db,tx,ct);await tx.CommitAsync(ct);return result;
    }
    public async Task<ShopCurrencyDisplay> GetShopCurrencyDisplayAsync(int shopId,CancellationToken ct)
    {
        await using var db=new NpgsqlConnection(_connectionString);await db.OpenAsync(ct);await using var tx=await db.BeginTransactionAsync(IsolationLevel.RepeatableRead,ct);
        var config=await ReadCurrenciesAsync(db,tx,ct);
        var code=await db.ExecuteScalarAsync<string?>(new CommandDefinition("SELECT CurrencyCode FROM dbo.ShopDisplayCurrency WHERE ShopId=@shopId",new{shopId},tx,cancellationToken:ct));
        await tx.CommitAsync(ct);return new(shopId,code??config.PlatformCurrency,config,code is null);
    }
    public async Task<ShopCurrencyDisplay> ResetShopCurrencyDisplayAsync(int shopId,CancellationToken ct)
    {
        await using var db=new NpgsqlConnection(_connectionString);await db.OpenAsync(ct);await using var tx=await db.BeginTransactionAsync(ct);
        await db.ExecuteAsync(new CommandDefinition("SELECT Id FROM dbo.CurrencyDisplaySettings WHERE Id=1 FOR SHARE; DELETE FROM dbo.ShopDisplayCurrency WHERE ShopId=@shopId",new{shopId},tx,cancellationToken:ct));
        var config=await ReadCurrenciesAsync(db,tx,ct);await tx.CommitAsync(ct);return new(shopId,config.PlatformCurrency,config,true);
    }
    public async Task<ShopCurrencyDisplay> SetShopCurrencyDisplayAsync(int shopId,string code,CancellationToken ct)
    {
        await using var db=new NpgsqlConnection(_connectionString);await db.OpenAsync(ct);await using var tx=await db.BeginTransactionAsync(ct);
        await db.ExecuteAsync(new CommandDefinition("SELECT Id FROM dbo.CurrencyDisplaySettings WHERE Id=1 FOR SHARE",transaction:tx,cancellationToken:ct));
        if(!await db.ExecuteScalarAsync<bool>(new CommandDefinition("SELECT EXISTS(SELECT 1 FROM dbo.DisplayCurrencyDefinition WHERE Code=@code AND Enabled)",new{code},tx,cancellationToken:ct)))
            throw new ShopRegistrationException("请选择平台已启用的币种。",400);
        await db.ExecuteAsync(new CommandDefinition("INSERT INTO dbo.ShopDisplayCurrency(ShopId,CurrencyCode) VALUES(@shopId,@code) ON CONFLICT(ShopId) DO UPDATE SET CurrencyCode=EXCLUDED.CurrencyCode",new{shopId,code},tx,cancellationToken:ct));
        var config=await ReadCurrenciesAsync(db,tx,ct);await tx.CommitAsync(ct);return new(shopId,code,config);
    }
    private sealed record CurrencySettingsRow(long Revision,string PlatformCurrency);
}

public static class CurrencyDisplaySeed
{
    public static async Task EnsureAsync(NpgsqlConnection db,NpgsqlTransaction tx,CancellationToken ct)
    {
        var seeded=await db.ExecuteScalarAsync<bool>(new CommandDefinition("SELECT CommonCurrenciesSeeded FROM dbo.CurrencyDisplaySettings WHERE Id=1 FOR UPDATE",transaction:tx,cancellationToken:ct));
        if(seeded)return;
        var added=0;
        foreach(var currency in CommonDisplayCurrencies.Presets)
            added+=await db.ExecuteAsync(new CommandDefinition("""
                INSERT INTO dbo.DisplayCurrencyDefinition(Code,Name,Symbol,Rate,DecimalPlaces,Enabled)
                VALUES(@Code,@Name,@Symbol,@Rate,@DecimalPlaces,@Enabled) ON CONFLICT(Code) DO NOTHING
                """,currency,tx,cancellationToken:ct));
        await db.ExecuteAsync(new CommandDefinition("UPDATE dbo.CurrencyDisplaySettings SET CommonCurrenciesSeeded=true,Revision=Revision+@increment WHERE Id=1",new{increment=added>0?1:0},tx,cancellationToken:ct));
    }
}

public static class CurrencyDisplayEndpoints
{
    public static void MapCurrencyDisplay(this WebApplication app)
    {
        app.MapPost("/api/platform/currency-display/latest-rates",async(FetchCurrencyRates request,HttpContext c,PlatformAdminRepository repo,EcbCurrencyRateProvider provider,CancellationToken ct)=>
        {
            if(!Guid.TryParse(c.User.FindFirst("global_person_id")?.Value,out var person)||!await repo.IsPlatformAdminAsync(person,ct))return Results.Forbid();
            c.Response.Headers.CacheControl="no-store";
            try{return Results.Ok(await provider.FetchAsync(request,ct));}
            catch(ShopRegistrationException ex){return Results.Problem(ex.Message,statusCode:ex.StatusCode);}
        }).RequireAuthorization("PlatformAdmin");
        app.MapGet("/api/currency-display",async(HttpContext c,PlatformAdminRepository repo,CancellationToken ct)=>
        {c.Response.Headers.CacheControl="no-store";return Results.Ok(await repo.GetCurrencyDisplayAsync(ct));});
        app.MapPut("/api/platform/currency-display",async(SaveCurrencyDisplay request,HttpContext c,PlatformAdminRepository repo,CancellationToken ct)=>
        {
            if(!Guid.TryParse(c.User.FindFirst("global_person_id")?.Value,out var person)||!await repo.IsPlatformAdminAsync(person,ct))return Results.Forbid();
            try{return Results.Ok(await repo.SaveCurrencyDisplayAsync(request,ct));}
            catch(ShopRegistrationException ex){return Results.Problem(ex.Message,statusCode:ex.StatusCode);}
        }).RequireAuthorization("PlatformAdmin");
        var shops=app.MapGroup("/api/shops/{shopId:int}/currency-display").RequireAuthorization("ShopApplicant");
        shops.AddEndpointFilter(async(invocation,next)=>
        {
            var c=invocation.HttpContext;if(await PlatformMessageAccess.CheckAsync(c) is {} denied)return denied;
            var repo=c.RequestServices.GetRequiredService<PlatformAdminRepository>();var auth=c.RequestServices.GetRequiredService<IAuthorizationService>();
            var id=int.Parse(c.Request.RouteValues["shopId"]!.ToString()!,System.Globalization.CultureInfo.InvariantCulture);
            if(!(await auth.AuthorizeAsync(c.User,await repo.GetShopOwnershipAsync(id,c.RequestAborted),OwnershipRequirement.Shop)).Succeeded)return Results.Forbid();
            c.Response.Headers.CacheControl="no-store";return await next(invocation);
        });
        shops.MapGet("",async(int shopId,PlatformAdminRepository repo,CancellationToken ct)=>Results.Ok(await repo.GetShopCurrencyDisplayAsync(shopId,ct)));
        shops.MapDelete("",async(int shopId,PlatformAdminRepository repo,CancellationToken ct)=>Results.Ok(await repo.ResetShopCurrencyDisplayAsync(shopId,ct)));
        shops.MapPut("",async(int shopId,SelectShopCurrency request,PlatformAdminRepository repo,CancellationToken ct)=>
        {
            try{return Results.Ok(await repo.SetShopCurrencyDisplayAsync(shopId,request.CurrencyCode,ct));}
            catch(ShopRegistrationException ex){return Results.Problem(ex.Message,statusCode:ex.StatusCode);}
        });
    }
}
