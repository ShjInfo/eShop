using System.Globalization;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Serialization;
using Dapper;
using Npgsql;

namespace eShop.Shop.API;

public static class ShopProductMetadata
{
    public static DynamicParameters CreateParameters(ShopCatalogItem item, bool inventoryEnabled)
    {
        var parameters = new DynamicParameters(EditFields(item));

        if (inventoryEnabled) parameters.Add("ProductKey", item.ProductKey);
        return parameters;
    }

    public static DynamicParameters UpdateParameters(ShopCatalogItem item)
    {
        var parameters = new DynamicParameters(EditFields(item));
        parameters.Add("Id", item.Id);

        return parameters;
    }

    private static object EditFields(ShopCatalogItem item) => new
    {
        item.VariantJson, item.Barcode, item.Name, item.Description, item.Price, item.Published,
        item.CatalogTypeId, item.CatalogTypeName, item.CatalogBrandId, item.CatalogBrandName, item.Tags
    };

    private static readonly JsonSerializerOptions FingerprintOptions = new()
    {
        Converters = { new CanonicalDecimalConverter() }
    };

    internal static string InitialFingerprint(ShopCatalogItem item, decimal quantity)
    {
        var legacyPayload = new
        {
            item.ProductKey, item.Name, item.Description, item.Price, item.Published, item.CatalogTypeId,
            item.CatalogTypeName, item.CatalogBrandId, item.CatalogBrandName, Tags = item.Tags ?? [],
            Barcode = item.Barcode ?? "", SupplierId = item.SupplierId.GetValueOrDefault(), item.Variants,
            Quantity = quantity, item.InitialUnitCost
        };
        var payload = item.PurchaseFields is null
            ? JsonSerializer.SerializeToUtf8Bytes(legacyPayload, FingerprintOptions)
            : JsonSerializer.SerializeToUtf8Bytes(new { Product = legacyPayload, item.PurchaseFields }, FingerprintOptions);
        return Convert.ToHexString(SHA256.HashData(payload));
    }

    private sealed class CanonicalDecimalConverter : JsonConverter<decimal>
    {
        public override decimal Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
            => reader.GetDecimal();

        public override void Write(Utf8JsonWriter writer, decimal value, JsonSerializerOptions options)
            => writer.WriteRawValue(value.ToString("G29", CultureInfo.InvariantCulture));
    }
    public static async Task EnsureAsync(NpgsqlConnection connection, CancellationToken ct)
        => await ShopSchemaMigrator.EnsureAsync(connection, ct);

    public static async Task LockAttributeDefinitionsAsync(NpgsqlConnection connection, NpgsqlTransaction transaction, ShopCatalogItem item, CancellationToken ct)
    {
        var ids = item.Variants?.Values.Where(value => value.DefinitionId.HasValue)
            .Select(value => value.DefinitionId!.Value).Distinct().ToArray() ?? [];
        if (ids.Length == 0) return;
        var found = await connection.QueryAsync<long>(new CommandDefinition(
            "SELECT Id FROM dbo.HostedAttributeDefinition WHERE Id=ANY(@ids) ORDER BY Id FOR KEY SHARE",
            new { ids }, transaction, cancellationToken: ct));
        if (found.Count() != ids.Length)
            throw new ArgumentException("有已关联的属性定义不在本店或已删除，请重新选择。");
    }

    public static async Task PreserveExistingVariantsAsync(NpgsqlConnection connection, NpgsqlTransaction transaction, ShopCatalogItem item, CancellationToken ct)
    {
        var variants = item.Variants;
        if (variants is { AllowsCoupons: not null, AllowsComments: not null, AllowsRatings: not null,
            TrialMode: not null, TrialTerms: not null, HasPurchaseLottery: not null, LotteryTerms: not null }) return;
        var json = await connection.ExecuteScalarAsync<string?>(new CommandDefinition(
            "SELECT VariantConfiguration::text FROM dbo.Product WHERE Id=@Id AND NOT Deleted FOR UPDATE",
            new { item.Id }, transaction, cancellationToken: ct));
        if (json is null) return;
        var existing = System.Text.Json.JsonSerializer.Deserialize<ShopVariantConfiguration>(json)!;
        if (variants is null)
            NormalizeVariants(existing, item.Price);
        else
            item.Variants = variants with
            {
                AllowsCoupons = variants.AllowsCoupons ?? existing.AllowsCoupons,
                AllowsComments = variants.AllowsComments ?? existing.AllowsComments,
                AllowsRatings = variants.AllowsRatings ?? existing.AllowsRatings,
                TrialMode = variants.TrialMode ?? existing.TrialMode,
                TrialTerms = variants.TrialTerms ?? existing.TrialTerms,
                HasPurchaseLottery = variants.HasPurchaseLottery ?? existing.HasPurchaseLottery,
                LotteryTerms = variants.LotteryTerms ?? existing.LotteryTerms
            };
    }

    public static async Task<ShopProductPurchaseDetails> ReadPurchaseDetailsAsync(NpgsqlConnection db, long id, CancellationToken ct)
    {
        using var rows = await db.QueryMultipleAsync(new CommandDefinition("""
            SELECT p.PurchaseUnit,p.PurchaseTaxRate,p.PriceIncludesTax,p.DefaultWarehouseId,sp.SupplierSku,
                   sp.PurchasePrice,sp.MinOrderQuantity,sp.LeadTimeDays
            FROM dbo.Product p LEFT JOIN dbo.CatalogSupplierProduct sp ON sp.ProductId=p.Id AND sp.IsPrimary
            WHERE p.Id=@id AND NOT p.Deleted;
            SELECT InventoryEnabled FROM dbo.ShopInstance WHERE Id=1;
            SELECT w.Name WarehouseName,b.QuantityOnHand OnHand,b.QuantityReserved Reserved,b.QuantityAvailable Available
            FROM dbo.InventoryBalance b JOIN dbo.Warehouse w ON w.Id=b.WarehouseId
            WHERE b.ProductId=@id ORDER BY w.Name,w.Id;
            """, new { id }, cancellationToken: ct));
        var fields = await rows.ReadSingleOrDefaultAsync<ShopProductPurchaseFields>()
            ?? throw new ShopOperationException("商品不存在。", 404, "not_found");
        var enabled = await rows.ReadSingleAsync<bool>();
        var warehouses = (await rows.ReadAsync<ShopProductWarehouseStock>()).ToArray();
        return new(fields, enabled, enabled ? warehouses : []);
    }

    public static async Task<ShopProductPurchaseReadiness> ReadPurchaseReadinessAsync(NpgsqlConnection db, long id, CancellationToken ct)
    {
        var row = await db.QuerySingleOrDefaultAsync<ReadinessFlags>(new CommandDefinition("""
            SELECT length(btrim(p.Name))>0 HasName,COALESCE(s.IsActive,false) HasSupplier,
                   COALESCE(length(btrim(p.PurchaseUnit))>0,false) HasUnit,
                   p.PurchaseTaxRate BETWEEN 0 AND 1 HasTax,COALESCE(w.IsActive,false) HasWarehouse,
                   (NOT p.IsPerishable OR p.ShelfLifeDays IS NOT NULL) HasShelfLife
            FROM dbo.Product p
            LEFT JOIN dbo.CatalogSupplierProduct sp ON sp.ProductId=p.Id AND sp.IsPrimary
            LEFT JOIN dbo.CatalogSupplier s ON s.Id=sp.SupplierId
            LEFT JOIN dbo.Warehouse w ON w.Id=p.DefaultWarehouseId
            WHERE p.Id=@id AND NOT p.Deleted
            """, new { id }, cancellationToken: ct))
            ?? throw new ShopOperationException("商品不存在。", 404, "not_found");
        var missing = new List<string>();
        if (!row.HasName) missing.Add("name");
        if (!row.HasSupplier) missing.Add("supplier");
        if (!row.HasUnit) missing.Add("unit");
        if (!row.HasTax) missing.Add("tax");
        if (!row.HasWarehouse) missing.Add("warehouse");
        if (!row.HasShelfLife) missing.Add("shelfLife");
        return new(row.HasName, row.HasSupplier, row.HasUnit, row.HasTax, row.HasWarehouse, row.HasShelfLife,
            missing.Count == 0, missing.ToArray());
    }

    private sealed record ReadinessFlags(bool HasName, bool HasSupplier, bool HasUnit, bool HasTax,
        bool HasWarehouse, bool HasShelfLife);
    private static ShopVariantConfiguration NormalizeVariants(ShopVariantConfiguration config, decimal price)
    {
        const decimal maxAmount = 99999999999999.9999m;
        if (config.Values is null || config.Combinations is null || config.Values.Length > 100 || config.Combinations.Length > 200)
            throw new ArgumentException("每件商品最多设置 100 个属性值和 200 个属性组合。");
        if (price < 0 || price > maxAmount)
            throw new ArgumentException("商品基础售价超出允许范围。");
        bool ValidAdjustment(decimal amount) => amount >= -maxAmount && amount <= maxAmount && decimal.Round(amount, 4) == amount;
        bool ValidPrice(decimal amount) => amount >= 0 && amount <= maxAmount;
        var tiers = config.QuantityPrices ?? [];
        var trialMode = config.TrialMode ?? "None";
        if (trialMode is not ("None" or "TryBeforeBuying" or "PayWhenSatisfied"))
            throw new ArgumentException("试用活动方式无效。");
        var trialTerms = config.TrialTerms?.Trim() ?? "";
        var lotteryTerms = config.LotteryTerms?.Trim() ?? "";
        if (trialTerms.Length > 2000 || lotteryTerms.Length > 2000 ||
            (trialMode != "None" && trialTerms.Length == 0) || (config.HasPurchaseLottery == true && lotteryTerms.Length == 0))
            throw new ArgumentException("启用尝、奖活动须填写完整规则，规则最多2000字。");
        if (tiers.Length > 100 || tiers.Any(tier => tier is null || tier.MinimumQuantity < 2
            || !ValidPrice(tier.UnitPrice) || !ValidAdjustment(tier.UnitPrice))
            || tiers.Select(tier => tier.MinimumQuantity).Distinct().Count() != tiers.Length)
            throw new ArgumentException("最多设置 100 档阶梯价，起购数量须大于 1 且不可重复，单价须为有效金额。");
        var offer = config.Offer;
        if (offer is not null)
        {
            if (offer.StartsAt >= offer.EndsAt)
                throw new ArgumentException("优惠结束时间必须晚于开始时间。");
            if (!ValidAdjustment(offer.Discount) || offer.Discount <= 0 || (offer.IsPercentage && offer.Discount > 100))
                throw new ArgumentException("优惠减价须大于零，百分比减价不得超过 100%。");
            offer = offer with { StartsAt = offer.StartsAt.ToUniversalTime(), EndsAt = offer.EndsAt.ToUniversalTime() };
        }
        var basePrices = tiers.Select(tier => tier.UnitPrice).Append(price).ToArray();
        var values = new Dictionary<Guid, ShopVariantValue>();
        var names = new Dictionary<string, HashSet<string>>(StringComparer.OrdinalIgnoreCase);
        var settings = new Dictionary<string, (int Kind, long? DefinitionId, bool Required, int Control)>(StringComparer.OrdinalIgnoreCase);
        foreach (var value in config.Values)
        {
            if (value is null || value.Id == Guid.Empty || string.IsNullOrWhiteSpace(value.Attribute)
                || string.IsNullOrWhiteSpace(value.Value) || value.Attribute.Trim().Length > 200 || value.Value.Trim().Length > 400
                || !ValidAdjustment(value.PriceAdjustment) || basePrices.Any(basePrice => !ValidPrice(basePrice + value.PriceAdjustment)))
                throw new ArgumentException("请检查属性名、属性值和加减价，修正后售价须在允许范围内。");
            var normalized = value with { Attribute = value.Attribute.Trim(), Value = value.Value.Trim() };
            if (normalized.Kind is < 0 or > 2)
                throw new ArgumentException("属性类别无效。");
            if (normalized.Kind == 1)
            {
                if (!decimal.TryParse(normalized.Value, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var number))
                    throw new ArgumentException("数字属性须填写有效数字。");
                normalized = normalized with { Value = number.ToString("G29", System.Globalization.CultureInfo.InvariantCulture) };
            }
            if (normalized.Kind == 2)
            {
                if (!bool.TryParse(normalized.Value, out var flag))
                    throw new ArgumentException("布尔属性须选择是或否。");
                normalized = normalized with { Value = flag ? "true" : "false" };
            }
            if (normalized.DefinitionId is <= 0 || normalized.Control is < 0 or > 4
                || normalized.Control == 2 && normalized.Kind != 1
                || normalized.Control == 3 && normalized.Kind != 2)
                throw new ArgumentException("请选择与属性类别匹配的控件。");
            var setting = (normalized.Kind, normalized.DefinitionId, normalized.Required, normalized.Control);
            if (!settings.TryAdd(normalized.Attribute, setting) && settings[normalized.Attribute] != setting)
                throw new ArgumentException("同名属性的类别、来源、必填和控件配置必须一致。");
            if (!names.TryGetValue(normalized.Attribute, out var options))
                names.Add(normalized.Attribute, options = new(StringComparer.OrdinalIgnoreCase));
            if (!values.TryAdd(normalized.Id, normalized) || !options.Add(normalized.Value))
                throw new ArgumentException("同一属性下不能有重复的属性值。");
        }
        if (settings.Values.Where(setting => setting.DefinitionId.HasValue).GroupBy(setting => setting.DefinitionId).Any(group => group.Count() > 1))
            throw new ArgumentException("同一属性定义只能关联一次。");
        var combinations = new HashSet<string>(StringComparer.Ordinal);
        foreach (var combination in config.Combinations)
        {
            if (combination?.ValueIds is not { Length: > 0 } ids || ids.Length > values.Count || !ValidAdjustment(combination.PriceAdjustment))
                throw new ArgumentException("请选择组合属性值并填写有效的组合加减价。");
            var attributes = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var adjustment = combination.PriceAdjustment;
            foreach (var id in ids)
            {
                if (!values.TryGetValue(id, out var value) || !attributes.Add(value.Attribute))
                    throw new ArgumentException("组合必须使用本商品的属性值，每个属性只能选择一个值。");
                adjustment += value.PriceAdjustment;
            }
            if (basePrices.Any(basePrice => !ValidPrice(basePrice + adjustment)))
                throw new ArgumentException("组合修正后售价须在允许范围内。");
            if (!combinations.Add(string.Join(",", ids.Order())))
                throw new ArgumentException("不能重复添加相同的属性组合。");
        }
        return config with
        {
            Values = config.Values.Select(x => values[x.Id]).ToArray(),
            QuantityPrices = tiers.OrderBy(tier => tier.MinimumQuantity).ToArray(),
            Offer = offer, TrialMode = config.TrialMode is null ? null : trialMode,
            TrialTerms = config.TrialTerms is null ? null : trialTerms,
            HasPurchaseLottery = config.HasPurchaseLottery, LotteryTerms = config.LotteryTerms is null ? null : lotteryTerms
        };
    }

    public static void Normalize(ShopCatalogItem item)
    {
        if (item.Variants is { } variants) item.Variants = NormalizeVariants(variants, item.Price);
        if(item.Barcode is not null)
        {
            item.Barcode=item.Barcode.Trim();
            if(item.Barcode.Length>50||item.Barcode.Any(char.IsControl))throw new ArgumentException("商品条码最多 50 个字符，不能包含控制字符。");
        }
        if (item.PurchaseFields is { } fields)
        {
            var unit = string.IsNullOrWhiteSpace(fields.PurchaseUnit) ? null : fields.PurchaseUnit.Trim();
            var sku = string.IsNullOrWhiteSpace(fields.SupplierSku) ? null : fields.SupplierSku.Trim();
            static bool ValidAmount(decimal amount) =>
                amount >= 0 && amount < 100_000_000_000_000m && decimal.Round(amount, 4) == amount;
            if (unit?.Length > 20 || unit?.Any(char.IsControl) == true || sku?.Length > 80 ||
                sku?.Any(char.IsControl) == true || fields.PurchaseTaxRate > 1 || !ValidAmount(fields.PurchaseTaxRate) ||
                fields.DefaultWarehouseId is <= 0 || fields.PurchasePrice is decimal price && !ValidAmount(price) ||
                fields.MinOrderQuantity is decimal quantity && (quantity <= 0 || !ValidAmount(quantity)) ||
                fields.LeadTimeDays is < 0 or > 3650)
                throw new ShopOperationException("采购单位、税率、供应商 SKU、采购价、起订量或提前期无效。", 400, "validation_error");
            item.PurchaseFields = fields with { PurchaseUnit = unit, SupplierSku = sku };
        }
        if(item.SupplierId is <0)throw new ArgumentException("供货商选项无效。");
        item.CatalogTypeName??=item.CatalogType?.Type;
        item.CatalogBrandName??=item.CatalogBrand?.Brand;
        if(item.CatalogTypeName?.Length>400||item.CatalogBrandName?.Length>400
            ||item.Tags?.Length>100||item.Tags?.Any(x=>x?.Length>400)==true)
            throw new ArgumentException("分类、品牌及标签名称最多 400 字，标签最多 100 个。");
        item.CatalogTypeName=item.CatalogTypeName?.Trim();item.CatalogBrandName=item.CatalogBrandName?.Trim();
        if(item.Tags is not null)item.Tags=item.Tags.Where(x=>!string.IsNullOrWhiteSpace(x)).Select(x=>x.Trim()).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
    }
}

public sealed partial class ShopCatalogRepository
{
    public async Task<ShopCatalogItem> CreateItemAsync(ShopCatalogItem item, CancellationToken cancellationToken)
    {
        const string sql = """
            INSERT INTO dbo.Product(Name,ShortDescription,Price,StockQuantity,TrackInventory,Published,Deleted,CatalogTypeId,CatalogTypeName,CatalogBrandId,CatalogBrandName,Tags,Gtin,VariantConfiguration)
            VALUES(@Name,@Description,@Price,0,true,@Published,false,@CatalogTypeId,@CatalogTypeName,@CatalogBrandId,@CatalogBrandName,COALESCE(@Tags,ARRAY[]::text[]),COALESCE(@Barcode,''),CAST(@VariantJson AS jsonb)) RETURNING Id::int;
            """;
        await using var connection = await OpenConnectionAsync(cancellationToken);
        await using var tx=await connection.BeginTransactionAsync(cancellationToken);
        var state = await ShopOperationGate.EnsureWritableAsync(connection, tx, cancellationToken);
        Validate(item);
        if (state.InventoryEnabled)
        {
            var saved = await CreateInventoryProductAsync(connection, tx, item, cancellationToken);
            await tx.CommitAsync(cancellationToken);
            return saved;
        }
        await LockPurchaseWarehouseAsync(connection, tx, item.PurchaseFields, cancellationToken);
        await LockProductSupplierAsync(connection,tx,item.SupplierId,cancellationToken);
        await ShopProductMetadata.LockAttributeDefinitionsAsync(connection,tx,item,cancellationToken);
        item.Id = await connection.ExecuteScalarAsync<int>(new CommandDefinition(sql,
            ShopProductMetadata.CreateParameters(item, false), tx, cancellationToken: cancellationToken));
        await SaveProductSupplierAsync(connection,tx,item.Id,item.SupplierId,cancellationToken);
        await SavePurchaseFieldsAsync(connection, tx, item.Id, item.PurchaseFields, cancellationToken);
        await AuditProductAsync(connection, tx, item.Id, "Create", null, cancellationToken);
        await tx.CommitAsync(cancellationToken);
        return (await GetItemAsync(item.Id, cancellationToken, includeUnpublished: true))!;
    }

    public async Task<ShopCatalogItem?> UpdateItemAsync(int id, ShopCatalogItem item, CancellationToken cancellationToken)
    {
        const string sql = """
            UPDATE dbo.Product SET Name=@Name,ShortDescription=@Description,Price=@Price,Gtin=COALESCE(@Barcode,Gtin),
                VariantConfiguration=COALESCE(CAST(@VariantJson AS jsonb),VariantConfiguration),
                CatalogTypeId=CASE WHEN @CatalogTypeName IS NULL THEN CatalogTypeId ELSE @CatalogTypeId END,CatalogTypeName=COALESCE(@CatalogTypeName,CatalogTypeName),
                CatalogBrandId=CASE WHEN @CatalogBrandName IS NULL THEN CatalogBrandId ELSE @CatalogBrandId END,CatalogBrandName=COALESCE(@CatalogBrandName,CatalogBrandName),Tags=COALESCE(@Tags,Tags),Published=@Published,UpdatedOnUtc=CURRENT_TIMESTAMP
            """;
        item.Id = id;
        await using var connection = await OpenConnectionAsync(cancellationToken);
        await using var tx=await connection.BeginTransactionAsync(cancellationToken);
        await ShopOperationGate.EnsureWritableAsync(connection, tx, cancellationToken);
        Validate(item);
        await LockPurchaseWarehouseAsync(connection, tx, item.PurchaseFields, cancellationToken);
        await LockProductSupplierAsync(connection,tx,item.SupplierId,cancellationToken);
        await ShopProductMetadata.LockAttributeDefinitionsAsync(connection,tx,item,cancellationToken);
        var before = await ReadProductAuditAsync(connection, tx, id, cancellationToken, lockProduct: true);
        if (before is null) return null;
        await ShopProductMetadata.PreserveExistingVariantsAsync(connection, tx, item, cancellationToken);

        var affected = await connection.ExecuteAsync(new CommandDefinition(sql + " WHERE Id=@Id AND NOT Deleted",
            ShopProductMetadata.UpdateParameters(item), tx, cancellationToken: cancellationToken));
        if (affected > 0)
        {
            await SaveProductSupplierAsync(connection, tx, id, item.SupplierId, cancellationToken);
            await SavePurchaseFieldsAsync(connection, tx, id, item.PurchaseFields, cancellationToken);
            await AuditProductAsync(connection, tx, id, "Edit", before, cancellationToken);
        }
        await tx.CommitAsync(cancellationToken);
        return affected == 0 ? null : await GetItemAsync(id, cancellationToken, includeUnpublished: true);
    }


    private static void Validate(ShopCatalogItem item)
    {
        ShopProductMetadata.Normalize(item);
        if (string.IsNullOrWhiteSpace(item.Name)) throw new ArgumentException("Product name is required.");
        if (item.Price < 0) throw new ArgumentOutOfRangeException(nameof(item.Price));
        if (item.InitialQuantity > 0)
            throw new ShopOperationException("请通过期初库存或库存调整录入数量。", 409, "use_opening_stock");
        if (item.InitialQuantity < 0)
            throw new ArgumentOutOfRangeException(nameof(item.InitialQuantity));
    }

    private static async Task<ShopCatalogItem> CreateInventoryProductAsync(NpgsqlConnection db, NpgsqlTransaction tx,
        ShopCatalogItem item, CancellationToken ct)
    {
        const string operation = "ProductCreate";
        if (item.ProductKey == Guid.Empty)
            throw new ShopOperationException("请提供稳定的商品键。", 400);

        var key = item.ProductKey.ToString("D");
        var hash = ShopProductMetadata.InitialFingerprint(item, 0);
        var claimed = await db.ExecuteAsync(new CommandDefinition("""
            INSERT INTO dbo.ShopOperationRequest(Operation,RequestKey,RequestHash) VALUES(@operation,@key,@hash)
            ON CONFLICT (Operation,RequestKey) DO NOTHING
            """, new { operation, key, hash }, tx, cancellationToken: ct));
        if (claimed == 0)
        {
            var prior = await db.QuerySingleAsync<ProductCreateRequest>(new CommandDefinition("""
                SELECT RequestHash,ResultJson::text AS ResultJson FROM dbo.ShopOperationRequest
                WHERE Operation=@operation AND RequestKey=@key FOR UPDATE
                """, new { operation, key }, tx, cancellationToken: ct));
            if (prior.RequestHash != hash || prior.ResultJson is null)
                throw DuplicateProductRequest();
            return JsonSerializer.Deserialize<ShopCatalogItem>(prior.ResultJson)!;
        }

        await LockPurchaseWarehouseAsync(db, tx, item.PurchaseFields, ct);
        await LockProductSupplierAsync(db, tx, item.SupplierId, ct);
        await ShopProductMetadata.LockAttributeDefinitionsAsync(db, tx, item, ct);
        var id = await db.ExecuteScalarAsync<int?>(new CommandDefinition("""
            INSERT INTO dbo.Product(ProductKey,Name,ShortDescription,Price,StockQuantity,TrackInventory,Published,Deleted,
                CatalogTypeId,CatalogTypeName,CatalogBrandId,CatalogBrandName,Tags,Gtin,VariantConfiguration)
            VALUES(@ProductKey,@Name,@Description,@Price,0,true,@Published,false,@CatalogTypeId,@CatalogTypeName,
                @CatalogBrandId,@CatalogBrandName,COALESCE(@Tags,ARRAY[]::text[]),COALESCE(@Barcode,''),CAST(@VariantJson AS jsonb))
            ON CONFLICT (ProductKey) DO NOTHING RETURNING Id::int
            """, ShopProductMetadata.CreateParameters(item, true), tx, cancellationToken: ct));
        if (id is null)
            throw DuplicateProductRequest();

        await SaveProductSupplierAsync(db, tx, id.Value, item.SupplierId, ct);
        var actor = await ReadProductOperatorAsync(db, tx, ct);
        await SavePurchaseFieldsAsync(db, tx, id.Value, item.PurchaseFields, ct);

        var after = await ReadProductAuditAsync(db, tx, id.Value, ct);
        await ShopAuditWriter.WriteAsync(db, tx, "Product", item.ProductKey, "Create", actor, null,
            new { Product = after, InitialQuantity = 0m, InitialUnitCost = (decimal?)null }, ct);
        var result = (await ReadItemAsync(db, tx, id.Value, ct))!;
        await db.ExecuteAsync(new CommandDefinition("""
            UPDATE dbo.ShopOperationRequest SET ResultJson=CAST(@json AS jsonb)
            WHERE Operation=@operation AND RequestKey=@key
            """, new { operation, key, json = JsonSerializer.Serialize(result) }, tx, cancellationToken: ct));
        return result;
    }

    private static async Task LockPurchaseWarehouseAsync(NpgsqlConnection db, NpgsqlTransaction tx,
        ShopProductPurchaseFields? fields, CancellationToken ct)
    {
        if (fields?.DefaultWarehouseId is not long id) return;
        if (!await db.ExecuteScalarAsync<bool>(new CommandDefinition(
            "SELECT EXISTS(SELECT 1 FROM dbo.Warehouse WHERE Id=@id AND IsActive FOR SHARE)",
            new { id }, tx, cancellationToken: ct)))
            throw new ShopOperationException("默认仓库不存在或已停用。", 400, "validation_error");
    }

    private static async Task SavePurchaseFieldsAsync(NpgsqlConnection db, NpgsqlTransaction tx, int id,
        ShopProductPurchaseFields? fields, CancellationToken ct)
    {
        if (fields is null) return;
        await db.ExecuteAsync(new CommandDefinition("""
            UPDATE dbo.Product SET PurchaseUnit=@PurchaseUnit,PurchaseTaxRate=@PurchaseTaxRate,
                PriceIncludesTax=@PriceIncludesTax,DefaultWarehouseId=@DefaultWarehouseId
            WHERE Id=@id
            """, new { id, fields.PurchaseUnit, fields.PurchaseTaxRate, fields.PriceIncludesTax, fields.DefaultWarehouseId },
            tx, cancellationToken: ct));
        var rows = await db.ExecuteAsync(new CommandDefinition("""
            UPDATE dbo.CatalogSupplierProduct sp SET SupplierSku=@SupplierSku,PurchasePrice=@PurchasePrice,
                MinOrderQuantity=@MinOrderQuantity,LeadTimeDays=@LeadTimeDays
            FROM dbo.CatalogSupplier s
            WHERE sp.ProductId=@id AND sp.IsPrimary AND s.Id=sp.SupplierId AND s.IsActive
            """, new { id, fields.SupplierSku, fields.PurchasePrice, fields.MinOrderQuantity, fields.LeadTimeDays },
            tx, cancellationToken: ct));
        if (rows == 0 && (fields.SupplierSku is not null || fields.PurchasePrice is not null ||
                          fields.MinOrderQuantity is not null || fields.LeadTimeDays is not null))
            throw new ShopOperationException("请先选择启用的主供应商，再填写供应商采购资料。", 400, "validation_error");
    }
    // All catalog mutations are authorized against the shop owner before reaching this repository.
    private static Task<Guid?> ReadProductOperatorAsync(NpgsqlConnection db, NpgsqlTransaction tx, CancellationToken ct) =>
        db.ExecuteScalarAsync<Guid?>(new CommandDefinition(
            "SELECT OwnerGlobalPersonId FROM dbo.ShopInstance WHERE Id=1", transaction: tx, cancellationToken: ct));

    private static Task<ProductAudit?> ReadProductAuditAsync(NpgsqlConnection db, NpgsqlTransaction tx,
        int id, CancellationToken ct, bool lockProduct = false) =>
        db.QuerySingleOrDefaultAsync<ProductAudit>(new CommandDefinition("""
            SELECT ProductKey,Name,ShortDescription,Price,StockQuantity,Published,Deleted,CatalogTypeName,CatalogBrandName,Tags,Gtin,
                   VariantConfiguration::text AS VariantJson,p.PurchaseUnit,p.PurchaseTaxRate,p.PriceIncludesTax,p.DefaultWarehouseId,
                   (SELECT jsonb_build_object('supplierSku',SupplierSku,'purchasePrice',PurchasePrice,'minOrderQuantity',MinOrderQuantity,'leadTimeDays',LeadTimeDays)::text
                    FROM dbo.CatalogSupplierProduct WHERE ProductId=p.Id AND IsPrimary) AS SupplierPurchaseJson,
                   (SELECT SupplierId FROM dbo.CatalogSupplierProduct WHERE ProductId=p.Id AND IsPrimary) AS SupplierId
            FROM dbo.Product p WHERE Id=@id
            """ + (lockProduct ? " AND NOT Deleted FOR UPDATE OF p" : ""), new { id }, tx, cancellationToken: ct));

    private static async Task AuditProductAsync(NpgsqlConnection db, NpgsqlTransaction tx,
        int id, string action, ProductAudit? before, CancellationToken ct)
    {
        var after = (await ReadProductAuditAsync(db, tx, id, ct))!;
        var actor = await ReadProductOperatorAsync(db, tx, ct);
        await ShopAuditWriter.WriteAsync(db, tx, "Product", after.ProductKey, action, actor, before, after, ct);
    }

    private sealed class ProductAudit
    {
        public Guid ProductKey { get; init; }
        public string Name { get; init; } = "";
        public string? ShortDescription { get; init; }
        public decimal Price { get; init; }
        public decimal StockQuantity { get; init; }
        public bool Published { get; init; }
        public bool Deleted { get; init; }
        public string? CatalogTypeName { get; init; }
        public string? CatalogBrandName { get; init; }
        public string[] Tags { get; init; } = [];
        public string? Gtin { get; init; }
        public string? VariantJson { get; init; }
        public long? SupplierId { get; init; }
        public string? PurchaseUnit { get; init; }
        public decimal PurchaseTaxRate { get; init; }
        public bool PriceIncludesTax { get; init; }
        public long? DefaultWarehouseId { get; init; }
        public string? SupplierPurchaseJson { get; init; }
    }

    private static ShopOperationException DuplicateProductRequest() =>
        new("该商品键已存在，且没有匹配的首次创建请求。", 409, "duplicate_request");

    private sealed record ProductCreateRequest(string RequestHash, string? ResultJson);
}
