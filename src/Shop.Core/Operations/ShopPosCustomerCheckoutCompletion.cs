using System.Text.Json;
using Dapper;
using Npgsql;

namespace eShop.Shop.API;

internal static partial class ShopPos
{
    private sealed record CheckoutPosting(Guid PersonId,long? MemberId,Dictionary<long,decimal> Prices);
    private sealed record CheckoutToPost(long ShiftId,Guid PersonId,long? MemberId,string? MemberCode,
        string? CouponCode,long RedeemPoints,int SnapshotVersion,string Items,long? CompletedOrderId,string? CompletionHash);

    internal static async Task<PosReceipt> CompleteCustomerCheckoutAsync(NpgsqlConnection db,Guid key,Guid actor,bool owner,
        string mode,PosCheckoutCompletion input,bool sandboxEnabled,Func<CancellationToken,Task<bool>> checkOnline,CancellationToken ct)
    {
        if(input.Simulated&&(input.QrId is not null||input.FundAccountId is not null||input.Reference is not null))
            throw Invalid("模拟付款不能混用真实收款账户参数。");
        var hash=ChannelHash(new{actor,mode,input});
        await using var tx=await db.BeginTransactionAsync(ct);
        try
        {
            ShopOperationGate.EnsureInventoryEnabled(await ShopOperationGate.EnsureWritableAsync(db,tx,ct));
            if(await db.ExecuteScalarAsync<string?>(Cmd("SELECT HostingMode FROM dbo.ShopInstance WHERE Id=1",null,tx,ct))!=mode)
                throw Conflict("POS 承载方式不一致。","pos_hosting_mode_mismatch");
            await LockRequestAsync(db,tx,key,ct);
            var row=await ReadCustomerCheckoutAsync(db,key,null,actor,owner,mode,ct,tx)
                ??throw new ShopOperationException("清单不存在或不属于当前操作员。",404,"not_found");
            var data=await db.QuerySingleAsync<CheckoutToPost>(Cmd("""
                SELECT c.ShiftId,c.PersonId,c.MemberId,m.MemberCode,c.CouponCode,c.RedeemPoints,c.SnapshotVersion::int SnapshotVersion,
                    c.Items::text Items,c.CompletedOrderId,c.CompletionHash
                FROM dbo.PosCustomerCheckout c LEFT JOIN dbo.MemberPointAccount m ON m.Id=c.MemberId
                WHERE c.CheckoutKey=@key FOR UPDATE OF c
                """,new{key},tx,ct));
            if(row.State=="Completed")
            {
                if(data.CompletionHash!=hash)throw Conflict("此清单已按其他收款信息入账，请查看原小票。","duplicate_request");
                var original=await ReceiptAsync(db,data.CompletedOrderId!.Value,mode,tx,ct);
                await tx.CommitAsync(ct);return original;
            }
            if(row.State!="CustomerReportedPaid"||row.ReceiptReview!="Received")
                throw Conflict("请先确认客户付款申报，并记录已核实到账的依据。","pos_checkout_not_received");
            if(input.Simulated&&!sandboxEnabled)throw Conflict("当前后端未启用模拟支付。","pos_sandbox_disabled");
            if(data.SnapshotVersion!=1)
                throw Conflict("旧清单缺少完整优惠快照，不能直接转销售；请先核对款项后重新办理。","pos_checkout_legacy");
            if(data.MemberId is not null&&data.MemberCode is null)throw Conflict("原会员记录不可用，请核对本单。","pos_checkout_changed");
            if(!input.Simulated)
            {
                if(input.QrId is not >0||input.FundAccountId is not >0)
                    throw Invalid("请选择实际到账的商户收款码和银行账户。");
                var provider=await db.ExecuteScalarAsync<string?>(Cmd("SELECT Provider FROM dbo.ShopPaymentQr WHERE Id=@QrId AND FundAccountId=@FundAccountId AND IsActive",input,tx,ct));
                if(provider is null||row.ReportedMethod is "WeChat" or "Alipay"&&provider!=row.ReportedMethod)
                    throw Conflict("实际收款码与客户申报方式不符，请重新核对。","pos_checkout_payment_mismatch");
            }
            var items=JsonSerializer.Deserialize<PosCheckoutItem[]>(data.Items)??throw Invalid("清单快照损坏。");
            var sale=new PosSaleInput(key,data.ShiftId,items.Select(x=>new PosSaleLine(x.ProductId,x.Quantity)).ToArray(),
                new(input.Simulated?"Sandbox":"Manual","AggregateQr",row.Amount,input.FundAccountId,input.Reference,input.QrId),
                data.MemberCode,data.CouponCode,row.Amount,data.RedeemPoints);
            var receipt=await SellCoreAsync(db,tx,actor,owner,mode,"customer-checkout:"+key.ToString("N"),sale,sandboxEnabled,checkOnline,ct,
                null,null,new(data.PersonId,data.MemberId,items.ToDictionary(x=>x.ProductId,x=>x.UnitPrice)));
            await db.ExecuteAsync(Cmd("""
                UPDATE dbo.PosCustomerCheckout SET State='Completed',CompletedOrderId=@OrderId,
                    CompletionHash=@hash,CompletedOnUtc=now() AT TIME ZONE 'UTC' WHERE CheckoutKey=@key
                """,new{key,receipt.OrderId,hash},tx,ct));
            await Audit(db,tx,actor,"PosCustomerCheckout",key,"Completed",new{receipt.OrderId,receipt.ReceiptNumber,receipt.Amount,input.Simulated},ct);
            await tx.CommitAsync(ct);return receipt;
        }
        catch(LossDenied error)
        {
            await tx.RollbackAsync(ct);await PersistLossDenialAsync(db,error,ct);throw;
        }
    }
}
