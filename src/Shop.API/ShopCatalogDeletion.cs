using Dapper;

namespace eShop.Shop.API;

public sealed class ProductDeletionConflictException(string message):InvalidOperationException(message);

public sealed partial class ShopCatalogRepository
{
    public Task<bool> UnpublishItemAsync(int id,CancellationToken cancellationToken)=>SetPublicationAsync(id,false,cancellationToken);
    public async Task<bool> SetPublicationAsync(int id,bool published,CancellationToken cancellationToken)
    {
        await using var db=await OpenConnectionAsync(cancellationToken);
        await using var tx = await db.BeginTransactionAsync(cancellationToken);
        try { await ShopOperationGate.EnsureWritableAsync(db, tx, cancellationToken); }
        catch (ShopOperationException ex) when (ex.StatusCode == StatusCodes.Status423Locked)
        {
            throw new BadHttpRequestException(ex.Message, ex.StatusCode, ex);
        }
        var before = await ReadProductAuditAsync(db, tx, id, cancellationToken, lockProduct: true);
        if (before is null) return false;
        await db.ExecuteAsync(new CommandDefinition(
            "UPDATE dbo.Product SET Published=@published,UpdatedOnUtc=CURRENT_TIMESTAMP WHERE Id=@id",
            new { id, published }, tx, cancellationToken: cancellationToken));
        await AuditProductAsync(db, tx, id, published ? "Publish" : "Unpublish", before, cancellationToken);
        await tx.CommitAsync(cancellationToken);
        return true;
    }
    public async Task<bool> DeleteItemAsync(int id,CancellationToken cancellationToken)
    {
        await using var db=await OpenConnectionAsync(cancellationToken);
        await using var tx=await db.BeginTransactionAsync(cancellationToken);
        var state = await ShopOperationGate.EnsureWritableAsync(db, tx, cancellationToken);
        // Cart changes and checkout also lock the product before adding references.
        var product = await ReadProductAuditAsync(db, tx, id, cancellationToken, lockProduct: true);
        if(product is null)return false;
        var reasons=new List<string>();
        await db.ExecuteAsync(new CommandDefinition("LOCK TABLE dbo.ProductAttributeValue IN SHARE MODE",transaction:tx,cancellationToken:cancellationToken));
        var hasStock=product.StockQuantity!=0||await db.ExecuteScalarAsync<bool>(new CommandDefinition(
            "SELECT EXISTS(SELECT 1 FROM dbo.ProductAttributeValue WHERE ProductId=@id AND StockQuantity<>0)",new{id},tx,cancellationToken:cancellationToken));
        // Older standalone deployments can also hold warehouse stock in this table.
        if(await db.ExecuteScalarAsync<bool>(new CommandDefinition("SELECT to_regclass('public.inventory_items') IS NOT NULL",transaction:tx,cancellationToken:cancellationToken)))
        {
            await db.ExecuteAsync(new CommandDefinition("LOCK TABLE public.inventory_items IN SHARE MODE",transaction:tx,cancellationToken:cancellationToken));
            hasStock|=await db.ExecuteScalarAsync<bool>(new CommandDefinition("""
                SELECT EXISTS(SELECT 1 FROM public.inventory_items WHERE "ProductKey"=@ProductKey
                    AND ("QuantityOnHand"<>0 OR "QuantityReserved"<>0 OR "QuantityAvailable"<>0))
                """,new{product.ProductKey},tx,cancellationToken:cancellationToken));
        }
        if (state.InventoryEnabled)
        {
            hasStock |= await db.ExecuteScalarAsync<bool>(new CommandDefinition("""
                SELECT EXISTS(SELECT 1 FROM dbo.InventoryBalance
                              WHERE ProductId=@id AND (QuantityOnHand>0 OR QuantityReserved>0))
                    OR EXISTS(SELECT 1 FROM dbo.InventoryReservation WHERE ProductId=@id AND Status=0)
                """, new { id }, tx, cancellationToken: cancellationToken));
        }
        if(hasStock)reasons.Add("仍有库存");
        const string pendingOrderSql = """
            SELECT EXISTS(
                SELECT 1 FROM dbo.ShopOrderItem i JOIN dbo.ShopOrder o ON o.Id=i.ShopOrderId
                WHERE o.OrderStatus NOT IN (4,6,8,9) AND o.DeliveryStatus<>2
                  AND (i.ProductId=@id OR i.ProductKey=@ProductKey OR (
                      i.IsBundle AND CAST(i.BundleSnapshotJson AS jsonb)
                          @> jsonb_build_array(jsonb_build_object('ProductId', @id))))
                  AND i.Quantity > (
                      SELECT COALESCE(sum(di.Quantity),0) FROM dbo.SalesDeliveryItem di
                      JOIN dbo.SalesDelivery h ON h.Id=di.SalesDeliveryId
                      WHERE di.ShopOrderItemId=i.Id AND h.Status=1))
            """;
        const string legacyOrderSql =
            "SELECT EXISTS(SELECT 1 FROM dbo.ShopOrderItem WHERE ProductId=@id OR ProductKey=@ProductKey)";
        var hasOrder = await db.ExecuteScalarAsync<bool>(new CommandDefinition(
            state.InventoryEnabled ? pendingOrderSql : legacyOrderSql,
            new { id, product.ProductKey }, tx, cancellationToken: cancellationToken));
        if(!hasOrder&&await db.ExecuteScalarAsync<bool>(new CommandDefinition(
            "SELECT to_regclass('dbo.hostedbundlereservation') IS NOT NULL",transaction:tx,cancellationToken:cancellationToken)))
            hasOrder=await db.ExecuteScalarAsync<bool>(new CommandDefinition(
                "SELECT EXISTS(SELECT 1 FROM dbo.HostedBundleReservation WHERE ProductId=@id)",new{id},tx,cancellationToken:cancellationToken));
        if(hasOrder)reasons.Add("已有订单记录");
        if(await db.ExecuteScalarAsync<bool>(new CommandDefinition("SELECT to_regclass('dbo.hostedcartitem') IS NOT NULL",transaction:tx,cancellationToken:cancellationToken)))
        {
            if(await db.ExecuteScalarAsync<bool>(new CommandDefinition(
                "SELECT EXISTS(SELECT 1 FROM dbo.HostedCartItem WHERE ProductId=@id OR ProductKey=@ProductKey)",
                new{id,product.ProductKey},tx,cancellationToken:cancellationToken)))reasons.Add("仍在客户购物车中");
        }
        if(await db.ExecuteScalarAsync<bool>(new CommandDefinition(
            "SELECT EXISTS(SELECT 1 FROM dbo.ShopBundleLine WHERE ProductId=@id)",
            new{id},tx,cancellationToken:cancellationToken)))reasons.Add("已加入商品套餐");
        if(reasons.Count>0)throw new ProductDeletionConflictException($"商品{string.Join("、",reasons)}，不能删除，只能下架。");
        await db.ExecuteAsync(new CommandDefinition(
            "UPDATE dbo.Product SET Deleted=true,Published=false,UpdatedOnUtc=CURRENT_TIMESTAMP WHERE Id=@id",new{id},tx,cancellationToken:cancellationToken));
        await AuditProductAsync(db, tx, id, "Delete", product, cancellationToken);
        await tx.CommitAsync(cancellationToken);
        return true;
    }
}

public static class ShopProductDeletion
{
    public static async Task<IResult> ExecuteAsync(Func<Task<bool>> delete)
    {
        try{return await delete()?Results.NoContent():Results.NotFound();}
        catch(ShopOperationException ex){return Results.Problem(ex.Message,statusCode:ex.StatusCode,type:ex.Type);}
        catch(ProductDeletionConflictException ex){return Results.Problem(ex.Message,statusCode:409,type:"urn:eshop:product-deletion-conflict");}
    }
}
