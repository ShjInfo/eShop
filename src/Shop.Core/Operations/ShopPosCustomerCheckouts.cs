using System.Text.Json;
using Dapper;
using Npgsql;

namespace eShop.Shop.API;

internal static partial class ShopPos
{
    internal static async Task<PosCustomerCheckout> PrepareCustomerCheckoutAsync(NpgsqlConnection db,Guid actor,bool owner,
        string mode,PosCustomerCheckoutInput input,CancellationToken ct,Func<string,CancellationToken,Task<Guid?>>? resolvePlatform=null,bool preview=false)
    {
        if(input.CheckoutKey==Guid.Empty||input.ShiftId<=0||input.Lines is not {Length:>0 and <=100}||
            input.Lines.Any(line=>line is null||line.ProductId<=0||line.Quantity is <=0 or >100000||decimal.Truncate(line.Quantity)!=line.Quantity||!preview&&line.OverridePrice.HasValue||line.OverridePrice is {} price&&!ValidMoney(price))||
            input.Lines.Select(line=>line.ProductId).Distinct().Count()!=input.Lines.Length||input.RedeemPoints<0||
            !preview&&(!ValidMoney(input.ExpectedAmount)||input.ExpectedAmount<=0))
            throw Invalid("预结算清单无效；改价商品暂不支持发送手机，请先核对原价、商品及数量。");
        var hash=ChannelHash(new{actor,mode,input});
        await using var tx=await db.BeginTransactionAsync(ct);
        ShopOperationGate.EnsureInventoryEnabled(await ShopOperationGate.EnsureWritableAsync(db,tx,ct));
        await LockRequestAsync(db,tx,input.CheckoutKey,ct);
        var shop=await db.QuerySingleAsync<CheckoutShop>(Cmd("SELECT GlobalShopId Id,Name,HostingMode FROM dbo.ShopInstance WHERE Id=1",null,tx,ct));
        if(shop.HostingMode is not null&&shop.HostingMode!=mode||input.Scope is { } scope&&(scope.ShopId!=shop.Id||scope.Cashier!=actor))
            throw new ShopOperationException("清单不属于当前店铺或收银员。",403,"forbidden");
        var previous=await db.QuerySingleOrDefaultAsync<CheckoutReplay>(Cmd(
            "SELECT Actor,RequestHash FROM dbo.PosCustomerCheckout WHERE CheckoutKey=@CheckoutKey",input,tx,ct));
        if(previous is not null&&!preview)
        {
            if(previous.Actor!=actor||previous.RequestHash!=hash)throw Conflict("清单编号已用于不同请求。","duplicate_request");
            var replay=await ReadCustomerCheckoutAsync(db,input.CheckoutKey,null,actor,owner,mode,ct,tx);
            await tx.CommitAsync(ct);return replay!;
        }
        var shift=await LockShift(db,tx,actor,owner,input.ShiftId,mode,ct);
        if(!preview&&await db.ExecuteScalarAsync<bool>(Cmd("SELECT EXISTS(SELECT 1 FROM dbo.PosCustomerCheckout WHERE Actor=@actor AND ShiftId=@ShiftId AND State='CustomerReportedPaid')",new{actor,input.ShiftId},tx,ct)))
            throw Conflict("客户已申报付款，请先核实并处理原清单，不能直接覆盖。","pos_checkout_review_required");
        long? member=null;
        Guid? person;
        if(preview&&string.IsNullOrWhiteSpace(input.MemberCode))person=null;
        else if(IsPlatformMemberCode(input.MemberCode))
            person=resolvePlatform is null?null:await resolvePlatform(input.MemberCode,ct);
        else
        {
            member=await FindMemberAsync(db,tx,input.MemberCode,ct)??throw Invalid("请先识别平台会员或已关联平台身份的本店会员。");
            person=await db.ExecuteScalarAsync<Guid?>(Cmd("SELECT PersonId FROM dbo.MemberPointAccount WHERE Id=@member",new{member},tx,ct));
        }
        if(person is null&&!(preview&&string.IsNullOrWhiteSpace(input.MemberCode)))throw Conflict("平台会员身份无效或二维码已过期，请客户重新出示平台会员码。","pos_customer_not_linked");
        if(member is null&&input.RedeemPoints>0)throw Invalid("平台会员结账不要求加入本店会员；本店积分抵扣须另行识别本店会员。");
        var products=(await db.QueryAsync<CheckoutProduct>(Cmd("""
            SELECT p.Id,p.Name,p.Price,p.TrackInventory,COALESCE(b.QuantityAvailable,0) Available
            FROM dbo.Product p LEFT JOIN dbo.InventoryBalance b ON b.ProductId=p.Id AND b.WarehouseId=@WarehouseId
            WHERE p.Id=ANY(@ids) AND NOT p.Deleted
                AND NOT EXISTS(SELECT 1 FROM dbo.UniquePhysicalGood g WHERE g.ProductId=p.Id)
                AND NOT EXISTS(SELECT 1 FROM dbo.LocalProductTerms t WHERE t.ProductId=p.Id)
            """,new{shift.WarehouseId,ids=input.Lines.Select(x=>x.ProductId).ToArray()},tx,ct))).ToDictionary(x=>x.Id);
        if(products.Count!=input.Lines.Length)throw Invalid("清单包含不存在或已删除的商品。");
        if(input.Lines.Any(line=>products[line.ProductId].TrackInventory&&products[line.ProductId].Available<line.Quantity))
            throw Conflict("本店可用库存不足，请重新核对数量。","pos_stock_insufficient");
        if(preview&&input.Lines.Any(line=>line.OverridePrice.HasValue)){
            if(!(await ShopStaffAuthorization.PosPermissionsAsync(db,actor,owner?"Owner":"Cashier",ct)).Contains(ShopStaffAuthorization.PriceOverride))throw new ShopOperationException("当前收银员没有改价权限。",403,"forbidden");
            foreach(var line in input.Lines.Where(x=>x.OverridePrice.HasValue))products[line.ProductId]=products[line.ProductId] with{Price=line.OverridePrice!.Value};
        }
        var prices=products.ToDictionary(x=>x.Key,x=>x.Value.Price);
        var coupon=LooksLikeGrant(input.CouponCode)
            ?await FindClaimedCouponAsync(db,tx,input.CouponCode!,member,input.Lines,prices,ct,person)
            :await FindCouponAsync(db,tx,input.CouponCode,ct);
        if(input.RedeemPoints>0&&await db.ExecuteScalarAsync<long>(Cmd("SELECT dbo.member_point_available(@member)",new{member},tx,ct))<input.RedeemPoints)
            throw Conflict("会员可用积分不足。","pos_points_insufficient");
        var items=input.Lines.Select(line=>new PosCheckoutItem(line.ProductId,products[line.ProductId].Name,line.Quantity,
            products[line.ProductId].Price,products[line.ProductId].Price*line.Quantity)).ToArray();
        var subtotal=items.Sum(x=>x.Amount);var discount=(coupon?.Discount??0)+PosPointPolicy.Discount(input.RedeemPoints);
        var amount=subtotal-discount;
        if(preview){
            if(amount<0)throw Invalid("优惠超过本单金额，请重新核对。");
            await tx.CommitAsync(ct);
            return new(input.CheckoutKey,shop.Id,shop.Name,"Preview",DateTime.UtcNow,DateTime.UtcNow.AddMinutes(5),subtotal,discount,amount,items);
        }
        if(amount<=0||amount!=input.ExpectedAmount)throw Conflict("商品价格或优惠已变化，请重新核对。","pos_checkout_amount_mismatch");
        // A cashier has one current phone preview per shift. Explicit re-send supersedes old previews.
        await db.ExecuteAsync(Cmd("""
            UPDATE dbo.PosCustomerCheckout SET State='Cancelled' WHERE Actor=@actor AND ShiftId=@ShiftId
              AND State IN ('PendingCustomer','CustomerConfirmed');
            INSERT INTO dbo.PosCustomerCheckout(CheckoutKey,Actor,Mode,ShiftId,TerminalId,PersonId,MemberId,
                RequestHash,Items,Subtotal,Discount,Amount,CouponCode,RedeemPoints,SnapshotVersion)
            VALUES(@CheckoutKey,@actor,@mode,@ShiftId,@TerminalId,@person,@member,@hash,CAST(@json AS jsonb),@subtotal,@discount,@amount,@CouponCode,@RedeemPoints,1)
            """,new{input.CheckoutKey,input.ShiftId,actor,mode,shift.TerminalId,person,member,hash,
                json=JsonSerializer.Serialize(items),subtotal,discount,amount,input.CouponCode,input.RedeemPoints},tx,ct));
        await Audit(db,tx,actor,"PosCustomerCheckout",input.CheckoutKey,"Prepared",new{amount,count=items.Length},ct);
        var result=await ReadCustomerCheckoutAsync(db,input.CheckoutKey,null,actor,owner,mode,ct,tx);
        await tx.CommitAsync(ct);return result!;
    }

    internal static async Task<PosCustomerCheckout[]> CustomerCheckoutsAsync(NpgsqlConnection db,Guid person,CancellationToken ct)
    {
        var keys=await db.QueryAsync<Guid>(Cmd("SELECT CheckoutKey FROM dbo.PosCustomerCheckout WHERE PersonId=@person ORDER BY CreatedOnUtc DESC LIMIT 10",new{person},null,ct));
        var rows=new List<PosCustomerCheckout>();
        foreach(var key in keys)
            if(await ReadCustomerCheckoutAsync(db,key,person,null,false,null,ct) is { } row)rows.Add(row);
        return rows.ToArray();
    }

    internal static async Task<PosCustomerCheckout?> ReadCustomerCheckoutAsync(NpgsqlConnection db,Guid key,Guid? person,
        Guid? actor,bool owner,string? mode,CancellationToken ct,NpgsqlTransaction? tx=null)
    {
        var row=await db.QuerySingleOrDefaultAsync<CheckoutRow>(Cmd("""
            SELECT c.CheckoutKey,s.GlobalShopId ShopId,s.Name ShopName,
                CASE WHEN c.State IN ('PendingCustomer','CustomerConfirmed') AND
                    (c.ExpiresOnUtc<=now() AT TIME ZONE 'UTC' OR sh.ClosedOnUtc IS NOT NULL) THEN 'Expired' ELSE c.State END State,
                c.CreatedOnUtc,c.ExpiresOnUtc,c.Subtotal,c.Discount,c.Amount,c.Items::text Items,
                c.ReportedMethod,c.ReportedReference,c.ReceiptReview,c.ReceiptReviewNote,c.CompletedOrderId,
                (SELECT o.ReceiptNumber FROM dbo.ShopOrder o WHERE o.Id=c.CompletedOrderId) ReceiptNumber,
                COALESCE((SELECT p.Provider='Sandbox' FROM dbo.PosPayment p WHERE p.ShopOrderId=c.CompletedOrderId),false) IsSimulated,
                COALESCE((SELECT json_agg(DISTINCT q.Provider)::text FROM dbo.ShopPaymentQr q JOIN dbo.FundAccount a ON a.Id=q.FundAccountId
                    WHERE q.IsActive AND a.IsActive AND a.Kind=1),'[]') PaymentMethods
            FROM dbo.PosCustomerCheckout c JOIN dbo.PosShift sh ON sh.Id=c.ShiftId CROSS JOIN dbo.ShopInstance s
            WHERE c.CheckoutKey=@key AND s.Id=1 AND
                ((CAST(@person AS uuid) IS NOT NULL AND c.PersonId=@person) OR (CAST(@actor AS uuid) IS NOT NULL AND (@owner OR c.Actor=@actor) AND c.Mode=@mode))
            """,new{key,person,actor,owner,mode},tx,ct));
        return row is null?null:new(row.CheckoutKey,row.ShopId,row.ShopName,row.State,
            DateTime.SpecifyKind(row.CreatedOnUtc,DateTimeKind.Utc),DateTime.SpecifyKind(row.ExpiresOnUtc,DateTimeKind.Utc),
            row.Subtotal,row.Discount,row.Amount,JsonSerializer.Deserialize<PosCheckoutItem[]>(row.Items)??[])
            {ReportedMethod=row.ReportedMethod,ReportedReference=row.ReportedReference,ReceiptReview=row.ReceiptReview,
                ReceiptReviewNote=row.ReceiptReviewNote,PaymentMethods=JsonSerializer.Deserialize<string[]>(row.PaymentMethods)??[],
                CompletedOrderId=row.CompletedOrderId,ReceiptNumber=row.ReceiptNumber,IsSimulated=row.IsSimulated};
    }

    internal static async Task<PosCustomerCheckout> DecideCustomerCheckoutAsync(NpgsqlConnection db,Guid key,Guid person,bool confirm,CancellationToken ct)
    {
        await using var tx=await db.BeginTransactionAsync(ct);
        await LockRequestAsync(db,tx,key,ct);
        var row=await ReadCustomerCheckoutAsync(db,key,person,null,false,null,ct,tx)
            ??throw new ShopOperationException("清单不存在。",404,"not_found");
        if(row.State is not ("PendingCustomer" or "CustomerConfirmed"))
            throw Conflict("清单已撤回、拒绝或过期，请联系收银员重新发送。","pos_checkout_inactive");
        ShopOperationGate.EnsureInventoryEnabled(await ShopOperationGate.EnsureWritableAsync(db,tx,ct));
        var state=confirm?"CustomerConfirmed":"CustomerDeclined";
        var updated=await db.ExecuteAsync(Cmd("""
            UPDATE dbo.PosCustomerCheckout c SET State=@state,DecidedOnUtc=now() AT TIME ZONE 'UTC'
            WHERE CheckoutKey=@key AND PersonId=@person AND State IN ('PendingCustomer','CustomerConfirmed')
              AND ExpiresOnUtc>now() AT TIME ZONE 'UTC'
              AND EXISTS(SELECT 1 FROM dbo.PosShift s WHERE s.Id=c.ShiftId AND s.ClosedOnUtc IS NULL)
            """,new{key,person,state},tx,ct));
        if(updated!=1)throw Conflict("清单已失效，请刷新后重新核对。","pos_checkout_inactive");
        if(row.State!=state)await Audit(db,tx,person,"PosCustomerCheckout",key,state,new{row.Amount},ct);
        var result=await ReadCustomerCheckoutAsync(db,key,person,null,false,null,ct,tx);
        await tx.CommitAsync(ct);return result!;
    }

    internal static async Task<PosCustomerCheckout> CancelCustomerCheckoutAsync(NpgsqlConnection db,Guid key,Guid actor,bool owner,string mode,CancellationToken ct)
    {
        await using var tx=await db.BeginTransactionAsync(ct);await LockRequestAsync(db,tx,key,ct);
        var row=await ReadCustomerCheckoutAsync(db,key,null,actor,owner,mode,ct,tx)
            ??throw new ShopOperationException("清单不存在。",404,"not_found");
        if(row.State is "PendingCustomer" or "CustomerConfirmed" or "CustomerReportedPaid")
        {
            await db.ExecuteAsync(Cmd("UPDATE dbo.PosCustomerCheckout SET State='Cancelled' WHERE CheckoutKey=@key",new{key},tx,ct));
            await Audit(db,tx,actor,"PosCustomerCheckout",key,"Cancelled",new{row.Amount,PreviousState=row.State,row.ReceiptReview},ct);
        }
        var result=await ReadCustomerCheckoutAsync(db,key,null,actor,owner,mode,ct,tx);
        await tx.CommitAsync(ct);return result!;
    }

    private sealed record CheckoutShop(int Id,string Name,string? HostingMode);
    private sealed record CheckoutProduct(long Id,string Name,decimal Price,bool TrackInventory,decimal Available);
    private sealed record CheckoutReplay(Guid Actor,string RequestHash);
    private sealed record CheckoutRow(Guid CheckoutKey,int ShopId,string ShopName,string State,DateTime CreatedOnUtc,
        DateTime ExpiresOnUtc,decimal Subtotal,decimal Discount,decimal Amount,string Items,
        string? ReportedMethod,string? ReportedReference,string? ReceiptReview,string? ReceiptReviewNote,long? CompletedOrderId,string? ReceiptNumber,bool IsSimulated,string PaymentMethods);

    internal static async Task<PosCustomerCheckout[]> ActiveStaffCheckoutsAsync(NpgsqlConnection db,Guid actor,string mode,long shift,CancellationToken ct)
    {
        var keys=await db.QueryAsync<Guid>(Cmd("""
            SELECT CheckoutKey FROM dbo.PosCustomerCheckout WHERE Actor=@actor AND Mode=@mode AND ShiftId=@shift
              AND (State='CustomerReportedPaid' OR State IN ('PendingCustomer','CustomerConfirmed') AND ExpiresOnUtc>now() AT TIME ZONE 'UTC')
            ORDER BY CreatedOnUtc DESC LIMIT 1
            """,new{actor,mode,shift},null,ct));
        var rows=new List<PosCustomerCheckout>();
        foreach(var key in keys)if(await ReadCustomerCheckoutAsync(db,key,null,actor,false,mode,ct) is { } row)rows.Add(row);
        return rows.ToArray();
    }

    internal static async Task<PosCustomerCheckout> ReportCustomerPaymentAsync(NpgsqlConnection db,Guid key,Guid person,PosCheckoutPaymentReport input,CancellationToken ct)
    {
        if(input.Method is not ("WeChat" or "Alipay" or "Other")||input.Reference?.Length>80||!ValidMoney(input.Amount))throw Invalid("付款申报信息无效。");
        await using var tx=await db.BeginTransactionAsync(ct);await LockRequestAsync(db,tx,key,ct);
        var row=await ReadCustomerCheckoutAsync(db,key,person,null,false,null,ct,tx)??throw new ShopOperationException("清单不存在。",404,"not_found");
        if(row.State is not ("CustomerConfirmed" or "CustomerReportedPaid"))throw Conflict("请先确认有效清单，再申报付款。","pos_checkout_inactive");
        if(input.Amount!=row.Amount)throw Conflict("申报金额与本单应付金额不符，请与收银员核对。","pos_checkout_amount_mismatch");
        var reference=string.IsNullOrWhiteSpace(input.Reference)?null:input.Reference.Trim();
        if(row.State=="CustomerReportedPaid")
        {
            if(row.ReportedMethod!=input.Method||row.ReportedReference!=reference)throw Conflict("已存在付款申报，请联系收银员核实。","duplicate_request");
            await tx.CommitAsync(ct);return row;
        }
        var changed=await db.ExecuteAsync(Cmd("""
            UPDATE dbo.PosCustomerCheckout c SET State='CustomerReportedPaid',ReportedMethod=@Method,
                ReportedReference=@reference,ReportedOnUtc=now() AT TIME ZONE 'UTC'
            WHERE CheckoutKey=@key AND PersonId=@person AND State='CustomerConfirmed'
              AND ExpiresOnUtc>now() AT TIME ZONE 'UTC'
              AND EXISTS(SELECT 1 FROM dbo.PosShift s WHERE s.Id=c.ShiftId AND s.ClosedOnUtc IS NULL)
            """,new{key,person,input.Method,reference},tx,ct));
        if(changed!=1)throw Conflict("清单已失效，请重新核对。","pos_checkout_inactive");
        await Audit(db,tx,person,"PosCustomerCheckout",key,"CustomerReportedPaid",new{input.Method,input.Amount,reference},ct);
        var result=await ReadCustomerCheckoutAsync(db,key,person,null,false,null,ct,tx);await tx.CommitAsync(ct);return result!;
    }

    internal static async Task<PosCustomerCheckout> ReviewCustomerReceiptAsync(NpgsqlConnection db,Guid key,Guid actor,bool owner,string mode,PosCheckoutReceiptReview input,CancellationToken ct)
    {
        if(input.Result is not ("Received" or "NotFound" or "AmountMismatch")||string.IsNullOrWhiteSpace(input.Note)||input.Note.Length>500)
            throw Invalid("请填写有效的到账核对结果与依据，最多 500 字。");
        await using var tx=await db.BeginTransactionAsync(ct);await LockRequestAsync(db,tx,key,ct);
        var row=await ReadCustomerCheckoutAsync(db,key,null,actor,owner,mode,ct,tx)??throw new ShopOperationException("清单不存在。",404,"not_found");
        if(row.State!="CustomerReportedPaid")throw Conflict("尚无客户付款申报，或清单已撤回。","pos_checkout_inactive");
        await db.ExecuteAsync(Cmd("UPDATE dbo.PosCustomerCheckout SET ReceiptReview=@Result,ReceiptReviewNote=@Note,ReceiptReviewedBy=@actor,ReceiptReviewedOnUtc=now() AT TIME ZONE 'UTC' WHERE CheckoutKey=@key",new{key,actor,input.Result,input.Note},tx,ct));
        await Audit(db,tx,actor,"PosCustomerCheckout",key,"ReceiptReviewed",new{input.Result,input.Note,row.Amount},ct);
        var result=await ReadCustomerCheckoutAsync(db,key,null,actor,owner,mode,ct,tx);await tx.CommitAsync(ct);return result!;
    }
}
