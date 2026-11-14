using System.Globalization;
using Dapper;
using eShop.StoreCommerce;
using Npgsql;

namespace eShop.PlatformAdmin.API;

public sealed partial class HostedShopCommerce
{
    public async Task<StoreAttributeDefinition[]> GetAttributeDefinitionsAsync(CancellationToken ct)
    {
        await using var db = await OpenAsync(ct);
        return (await db.QueryAsync<StoreAttributeDefinition>(new CommandDefinition(
            "SELECT Id,Name,Kind,ValuesText AS Values FROM dbo.HostedAttributeDefinition ORDER BY Name,Id", cancellationToken: ct))).ToArray();
    }

    public async Task<StoreAttributeDefinition> SaveAttributeDefinitionAsync(long? id, StoreAttributeInput input, CancellationToken ct)
    {
        var name = input.Name?.Trim() ?? "";
        if (name.Length is 0 or > 200 || name.Any(char.IsControl) || input.Kind is < 0 or > 2)
            throw new ShopRegistrationException("请填写有效的属性名称并选择类别。", 400);
        var options = input.Kind == 2 ? ["false", "true"]
            : (input.Values ?? "").Split('；', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);
        if (options.Length is 0 or > 100 || options.Any(option => option.Length > 400 || option.Any(char.IsControl)))
            throw new ShopRegistrationException("请填写 1 至 100 个有效选项，每项最多 400 字。", 400);
        if (input.Kind == 1)
        {
            for (var i = 0; i < options.Length; i++)
            {
                if (!decimal.TryParse(options[i], NumberStyles.Float, CultureInfo.InvariantCulture, out var value))
                    throw new ShopRegistrationException("数字选项须为有效数字，小数点用「.」。", 400);
                options[i] = value.ToString("G29", CultureInfo.InvariantCulture);
            }
        }
        if (options.Distinct(StringComparer.OrdinalIgnoreCase).Count() != options.Length)
            throw new ShopRegistrationException("属性选项不能重复。", 400);
        var sql = id.HasValue
            ? "UPDATE dbo.HostedAttributeDefinition SET Name=@name,Kind=@Kind,ValuesText=@values WHERE Id=@id"
            : "INSERT INTO dbo.HostedAttributeDefinition(Name,Kind,ValuesText) VALUES(@name,@Kind,@values)";
        await using var db = await OpenAsync(ct);
        try
        {
            return await db.QuerySingleOrDefaultAsync<StoreAttributeDefinition>(new CommandDefinition(
                sql + " RETURNING Id,Name,Kind,ValuesText AS Values",
                new { id, name, input.Kind, values = string.Join('；', options) }, cancellationToken: ct))
                ?? throw new ShopRegistrationException("属性不存在。", 404);
        }
        catch (PostgresException ex) when (ex.SqlState == PostgresErrorCodes.UniqueViolation)
        {
            throw new ShopRegistrationException("本店已有同名属性。", 409);
        }
    }

    public async Task<bool> DeleteAttributeDefinitionAsync(long id, CancellationToken ct)
    {
        await using var db = await OpenAsync(ct);
        await using var tx = await db.BeginTransactionAsync(ct);
        if (await db.ExecuteScalarAsync<long?>(new CommandDefinition(
            "SELECT Id FROM dbo.HostedAttributeDefinition WHERE Id=@id FOR UPDATE", new { id }, tx, cancellationToken: ct)) is null)
            return false;
        if (await db.ExecuteScalarAsync<bool>(new CommandDefinition("""
            SELECT EXISTS(SELECT 1 FROM dbo.Product WHERE NOT Deleted AND VariantConfiguration @>
                jsonb_build_object('Values',jsonb_build_array(jsonb_build_object('DefinitionId',@id))))
            """, new { id }, tx, cancellationToken: ct)))
            throw new ShopRegistrationException("该属性已关联商品，请先在商品编辑页移除关联。", 409);
        await db.ExecuteAsync(new CommandDefinition("DELETE FROM dbo.HostedAttributeDefinition WHERE Id=@id",
            new { id }, tx, cancellationToken: ct));
        await tx.CommitAsync(ct);
        return true;
    }
}
