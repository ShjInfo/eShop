using System.Text.Json;
using Dapper;
using eShop.Chat;
using Npgsql;

namespace eShop.PlatformAdmin.API;

public sealed partial class HostedShopCommerce
{
    private const string ChatAddressReceiptSchema="""
        CREATE TABLE IF NOT EXISTS dbo.HostedChatAddressReceipt(
          CandidateId uuid PRIMARY KEY, ConversationId uuid NOT NULL, Subject text NOT NULL, OrderId uuid NOT NULL,
          OrderNumber text NOT NULL, OldAddress text NOT NULL, NewAddress text NOT NULL, AppliedOnUtc timestamptz NOT NULL DEFAULT clock_timestamp());
        """;
    public async Task<ChatOrder[]> ChatAddressOrdersAsync(string actor,CancellationToken ct)
    {
        await using var db=await OpenAsync(ct);
        return (await db.QueryAsync<ChatOrder>(new CommandDefinition("""
            SELECT r.RequestId Id,o.OrderNumber,o.RowVersion Revision,o.ShippingAddressJson ShippingAddress
            FROM dbo.HostedCheckoutRequest r JOIN dbo.ShopOrder o ON o.Id=r.ShopOrderId
            WHERE r.Subject=@actor AND o.OrderStatus IN(1,2,3) AND o.DeliveryStatus=0 AND o.FulfillmentStatus=0
            AND o.ShippingAddressJson IS NOT NULL AND o.ShippingAddressJson<>'{}'
            ORDER BY o.CreatedOnUtc DESC LIMIT 50
            """,new{actor},cancellationToken:ct))).ToArray();
    }
    public async Task<ChatAddressApplied> ApplyChatAddressAsync(string actor,Guid candidate,Guid conversation,Guid order,long revision,ChatAddressFields fields,CancellationToken ct)
    {
        fields=ChatAddressRules.Validate(fields);
        // Use the same shipping shape as checkout, without altering totals, payment or inventory.
        var address=JsonSerializer.Serialize(new{Recipient=fields.Recipient,Phone=fields.Phone,Address=fields.Address});
        await using var db=await OpenAsync(ct);await using var tx=await db.BeginTransactionAsync(ct);
        await db.ExecuteAsync(new CommandDefinition("SELECT pg_advisory_xact_lock(hashtextextended('chat-address-receipt-schema',0))",transaction:tx,cancellationToken:ct));
        await db.ExecuteAsync(new CommandDefinition(ChatAddressReceiptSchema,transaction:tx,cancellationToken:ct));
        await db.ExecuteAsync(new CommandDefinition("SELECT pg_advisory_xact_lock(hashtextextended(@key,0))",new{key="chat-address:"+candidate},tx,cancellationToken:ct));
        var existing=await db.QuerySingleOrDefaultAsync<AddressReceipt>(new CommandDefinition("SELECT Subject,OrderId,OrderNumber,NewAddress,ConversationId FROM dbo.HostedChatAddressReceipt WHERE CandidateId=@candidate",new{candidate},tx,cancellationToken:ct));
        if(existing is not null)
        {
            if(existing.Subject!=actor||existing.OrderId!=order||existing.NewAddress!=address||existing.ConversationId!=conversation)throw new ShopRegistrationException("地址确认请求已经用于其他订单或内容。",409);
            await tx.CommitAsync(ct);return new(candidate,order,existing.OrderNumber,address);
        }
        var row=await db.QuerySingleOrDefaultAsync<AddressOrder>(new CommandDefinition("""
            SELECT o.Id,o.OrderNumber,o.RowVersion,o.OrderStatus::int,o.DeliveryStatus::int,o.FulfillmentStatus::int,o.ShippingAddressJson
            FROM dbo.HostedCheckoutRequest r JOIN dbo.ShopOrder o ON o.Id=r.ShopOrderId
            WHERE r.Subject=@actor AND r.RequestId=@order FOR UPDATE OF o
            """,new{actor,order},tx,cancellationToken:ct))??throw new ShopRegistrationException("订单不属于本店当前客户。",404);
        if(row.RowVersion!=revision)throw new ShopRegistrationException("订单已变化，请重新选择订单并核对原收货信息。",409);
        if(row.OrderStatus is not(1 or 2 or 3)||row.DeliveryStatus!=0||row.FulfillmentStatus!=0||string.IsNullOrWhiteSpace(row.ShippingAddressJson)||row.ShippingAddressJson=="{}")
            throw new ShopRegistrationException("仅未发货的配送订单可改址；已发货请联系店主处理。",409);
        await db.ExecuteAsync(new CommandDefinition("""
            UPDATE dbo.ShopOrder SET ShippingAddressJson=@address,RowVersion=RowVersion+1,UpdatedOnUtc=clock_timestamp() WHERE Id=@Id;
            INSERT INTO dbo.HostedChatAddressReceipt(CandidateId,ConversationId,Subject,OrderId,OrderNumber,OldAddress,NewAddress)
            VALUES(@candidate,@conversation,@actor,@order,@OrderNumber,@ShippingAddressJson,@address);
            """,new{row.Id,row.OrderNumber,row.ShippingAddressJson,candidate,conversation,actor,order,address},tx,cancellationToken:ct));
        await tx.CommitAsync(ct);return new(candidate,order,row.OrderNumber,address);
    }
    private sealed record AddressOrder(long Id,string OrderNumber,long RowVersion,int OrderStatus,int DeliveryStatus,int FulfillmentStatus,string ShippingAddressJson);
    private sealed record AddressReceipt(string Subject,Guid OrderId,string OrderNumber,string NewAddress,Guid ConversationId);
}
