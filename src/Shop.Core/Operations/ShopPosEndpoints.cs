using System.Threading.RateLimiting;
using Dapper;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Npgsql;

namespace eShop.Shop.API;

internal static class ShopPosEndpoints
{
    private static readonly PartitionedRateLimiter<(Guid Actor,string Shop)> PickupLimiter =
        PartitionedRateLimiter.Create<(Guid Actor,string Shop),(Guid Actor,string Shop)>(key =>
            RateLimitPartition.GetFixedWindowLimiter(key,_=>new FixedWindowRateLimiterOptions
            { PermitLimit=20,Window=TimeSpan.FromMinutes(1),AutoReplenishment=true }));
    private static readonly HttpClient ConnectivityClient = new(new HttpClientHandler { AllowAutoRedirect = false })
    {
        Timeout = TimeSpan.FromSeconds(3)
    };

    internal static RouteGroupBuilder MapShopPos(this IEndpointRouteBuilder routes,
        Func<HttpContext, ShopOperationsRepository> repository, bool hosted,
        Func<HttpContext,CancellationToken,Task<bool>>? pickupOpen=null)
    {
        var mode = hosted ? "platform" : "local";
        var checkoutConfiguration=routes.ServiceProvider.GetRequiredService<IConfiguration>();
        var group = routes.MapGroup("/api/shop/pos").RequireAuthorization();
        if(hosted&&pickupOpen is not null)
            group.MapPost("/pickup/preview",(HttpContext c,PosPickupInput request)=>
                Run(c,false,async(db,actor,_,ct)=>
                {
                    using var lease=PickupLimiter.AttemptAcquire((actor,c.Request.RouteValues["shopId"]?.ToString()??""));
                    if(!lease.IsAcquired)throw new ShopOperationException("提货查询过于频繁。",429,"pickup_rate_limited");
                    return await ShopPickup.PreviewAsync(db,request,await pickupOpen(c,ct),ct);
                },permission:ShopStaffAuthorization.Cashier));
        if (hosted && pickupOpen is not null)
            group.MapPost("/pickup/redeem", (HttpContext c,PosPickupInput request) =>
                Run(c,false,async(db,actor,_,ct)=>
                {
                    using var lease=PickupLimiter.AttemptAcquire((actor,c.Request.RouteValues["shopId"]?.ToString()??""));
                    if(!lease.IsAcquired)throw new ShopOperationException("核销操作过于频繁。",429,"pickup_rate_limited");
                    return await ShopPickup.RedeemAsync(db,actor,request,await pickupOpen(c,ct),ct);
                },permission:ShopStaffAuthorization.Cashier));
        group.MapGet("/loss/rules", async Task<IResult> (HttpContext c) =>
            await Run(c, false, (db, _, _, ct) => ShopPos.GetLossRulesAsync(db, ct)));
        group.MapPut("/loss/rules", async Task<IResult> (HttpContext c) =>
            await Run(c, true, async (db, actor, _, ct) => await ShopPos.SetLossRulesAsync(db, actor,
                await ShopProcurementEndpoints.BodyAsync<PosLossRules>(c, ct, "POS 防损规则"), ct)));
        group.MapGet("/loss/log", (HttpContext c, string? type, Guid? cashier, DateTimeOffset? from, DateTimeOffset? to) =>
            Run(c, true, (db, _, _, ct) => ShopPos.ListLossAsync(db, mode, type, cashier, from, to, false, ct)));
        group.MapGet("/loss/approvals", async Task<IResult> (HttpContext c) =>
            await Run(c, false, (db, _, _, ct) => ShopPos.ListLossAsync(db, mode, null, null, null, null, true, ct),
                permission: ShopStaffAuthorization.Refund));
        group.MapPost("/loss/approvals/{id:guid}", (HttpContext c, Guid id) =>
            Run(c, false, async (db, actor, _, ct) => await ShopPos.DecideLossAsync(db, actor, mode, id,
                await ShopProcurementEndpoints.BodyAsync<PosLossDecision>(c, ct, "POS 防损审批"), ct),
                permission: ShopStaffAuthorization.Refund));
        group.MapPost("/loss/scans", async Task<IResult> (HttpContext c) =>
            await Run(c, false, async (db, actor, _, ct) => await ShopPos.RecordLossScanAsync(db, actor, mode,
                await ShopProcurementEndpoints.BodyAsync<PosLossScan>(c, ct, "POS 扫码异常"), ct)));
        group.MapGet("/payment-qrs", async Task<IResult> (HttpContext c, bool? usable) =>
            await Run(c, false, (db, _, owner, ct) => ShopPosQr.ListAsync(db, owner && usable != true, ct)));
        group.MapGet("/payment-qrs/{id:long}/image", (HttpContext c, long id) =>
            Run(c, false, async (db, _, owner, ct) =>
            {
                var file = await ShopPosQr.ImageAsync(db, id, owner, ct);
                c.Response.Headers["X-Content-Type-Options"] = "nosniff";
                return Results.File(file.Image, file.Mime);
            }));
        group.MapPost("/payment-qrs", async Task<IResult> (HttpContext c) => await Run(c, true, async (db, actor, _, ct) =>
            await ShopPosQr.SaveAsync(db, actor, null, await ShopProcurementEndpoints.BodyAsync<PosQrWrite>(c, ct, "收款码"), ct)))
            .WithMetadata(new Microsoft.AspNetCore.Mvc.RequestSizeLimitAttribute(360_000));
        group.MapPut("/payment-qrs/{id:long}", (HttpContext c, long id) => Run(c, true, async (db, actor, _, ct) =>
            await ShopPosQr.SaveAsync(db, actor, id, await ShopProcurementEndpoints.BodyAsync<PosQrWrite>(c, ct, "收款码"), ct)))
            .WithMetadata(new Microsoft.AspNetCore.Mvc.RequestSizeLimitAttribute(360_000));
        MapQrToggle("default", true);
        MapQrToggle("active", false);
        group.MapGet("/access", async Task<IResult> (HttpContext c) => await Run(c, false, (_, _, owner, _) => Task.FromResult(owner ? "Owner" : "Cashier")));
        group.MapGet("/session", async Task<IResult> (HttpContext c) =>
            await Run(c, false, (db, actor, _, ct) => SaleScopeAsync(db, actor, ct)));
        group.MapGet("/permissions", async Task<IResult> (HttpContext c) => await Run(c, false, async (db, actor, owner, ct) =>
            await ShopStaffAuthorization.PosPermissionsAsync(db, actor, owner ? "Owner" : "Cashier", ct)));
        group.MapGet("/products", (HttpContext c, string query, long? terminalId) =>
            Run(c, false, (db, _, _, ct) => ShopPos.ProductsAsync(db, mode, query, terminalId, ct)));
        group.MapGet("/terminals/{terminalId:long}/low-stock", (HttpContext c, long terminalId) =>
            Run(c, false, (db, _, _, ct) => ShopPos.ReadLowStockAsync(db, mode, terminalId, ct)));
        group.MapPut("/terminals/{terminalId:long}/products/{productId:long}/reorder-point",
            (HttpContext c, long terminalId, long productId) => Run(c, true, async (db, actor, _, ct) =>
                await ShopPos.SetReorderPointAsync(db, actor, mode, Key(c), terminalId, productId,
                    await ShopProcurementEndpoints.BodyAsync<PosReorderPoint>(c, ct, "补货阈值"), ct)));
        group.MapGet("/terminals/{id:long}/shift", (HttpContext c, long id) =>
            Run(c, false, (db, actor, owner, ct) => ShopPos.ActiveAsync(db, mode, id, actor, owner, ct)));
        group.MapGet("/shifts/{id:long}/summary", (HttpContext c, long id) =>
            Run(c, false, (db, actor, owner, ct) => ShopPos.SummaryAsync(db, mode, id, actor, owner, ct), reportRead: true));
        group.MapGet("/members/{code}", (HttpContext c, string code) => Run(c, false,(db, _, _, ct) =>ShopPos.MemberAsync(db, code, ct)));
        group.MapGet("/member-plan",async Task<IResult>(HttpContext c)=>await Run(c,true,(db,_,_,ct)=>ShopPos.MemberConsumptionPlanAsync(db,true,ct)));
        group.MapPut("/member-plan",async Task<IResult>(HttpContext c)=>await Run(c,true,async(db,actor,_,ct)=>
            await ShopPos.SaveMemberConsumptionPlanAsync(db,actor,await ShopProcurementEndpoints.BodyAsync<ShopMemberConsumptionPlanWrite>(c,ct,"会员消费条款"),ct)));
        group.MapPost("/platform-customer/identify",async Task<IResult>(HttpContext c)=>await Run(c,false,async(_,_,_,ct)=>
        {
            var input=await ShopProcurementEndpoints.BodyAsync<PosPlatformMemberLookup>(c,ct,"识别平台会员");
            if(!ShopPos.IsPlatformMemberCode(input.Code)||await ShopPosPhoneResolver.ResolveAsync(c,input.Code,ct) is null)
                throw new ShopOperationException("平台会员码无效或已过期。",404,"pos_member_not_found");
            return new PosMember(input.Code,0);
        }));
        group.MapPost("/customer-checkouts",async Task<IResult>(HttpContext c)=>await Run(c,false,async(db,actor,owner,ct)=>
        {
            var input=await ShopProcurementEndpoints.BodyAsync<PosCustomerCheckoutInput>(c,ct,"发送平台客户预结算清单");
            var result=await ShopPos.PrepareCustomerCheckoutAsync(db,actor,owner,mode,input,ct,(code,token)=>ShopPosPhoneResolver.ResolveAsync(c,code,token));
            if(ShopPos.IsPlatformMemberCode(input.MemberCode))await ShopPosPhoneResolver.NotifyAsync(c,input.MemberCode,result,ct);
            return result;
        }));
        group.MapGet("/customer-checkouts/{key:guid}",(HttpContext c,Guid key)=>Run(c,false,async(db,actor,owner,ct)=>
            await ShopPos.ReadCustomerCheckoutAsync(db,key,null,actor,owner,mode,ct)
                ??throw new ShopOperationException("清单不存在。",404,"not_found")));
        group.MapGet("/customer-checkouts/active",(HttpContext c,long shiftId)=>Run(c,false,
            (db,actor,_,ct)=>ShopPos.ActiveStaffCheckoutsAsync(db,actor,mode,shiftId,ct)));
        group.MapPost("/customer-checkouts/{key:guid}/receipt-review",async Task<IResult>(HttpContext c,Guid key)=>await Run(c,false,async(db,actor,owner,ct)=>
            await ShopPos.ReviewCustomerReceiptAsync(db,key,actor,owner,mode,
                await ShopProcurementEndpoints.BodyAsync<PosCheckoutReceiptReview>(c,ct,"核对客户付款申报"),ct)));
        group.MapPost("/customer-checkouts/{key:guid}/cancel",(HttpContext c,Guid key)=>Run(c,false,
            (db,actor,owner,ct)=>ShopPos.CancelCustomerCheckoutAsync(db,key,actor,owner,mode,ct)));
        group.MapGet("/customer-checkouts/options",async Task<IResult>(HttpContext c)=>await Run(c,false,(_,_,_,_)=>
            Task.FromResult(checkoutConfiguration.GetValue<bool>("Pos:SandboxEnabled"))));
        group.MapPost("/customer-checkouts/{key:guid}/complete",async Task<IResult>(HttpContext c,Guid key)=>await Run(c,false,
            async(db,actor,owner,ct)=>await ShopPos.CompleteCustomerCheckoutAsync(db,key,actor,owner,mode,
                await ShopProcurementEndpoints.BodyAsync<PosCheckoutCompletion>(c,ct,"确认到账并完成收银"),
                checkoutConfiguration.GetValue<bool>("Pos:SandboxEnabled"),token=>CheckOnlineAsync(checkoutConfiguration,token),ct)));
        group.MapPost("/members", async Task<IResult> (HttpContext c) => await Run(c, false, async (db, actor, _, ct) =>
            await ShopPos.RegisterMemberAsync(db, actor, mode, Key(c),
                await ShopProcurementEndpoints.BodyAsync<PosMemberInput>(c, ct, "会员"), ct)));
        group.MapPost("/coupons/quote", async Task<IResult> (HttpContext c) => await Run(c, false, async (db, _, _, ct) =>
        {
            var input=await ShopProcurementEndpoints.BodyAsync<PosCouponQuote>(c,ct,"优惠券试算");
            var person=ShopPos.IsPlatformMemberCode(input.MemberCode)?await ShopPosPhoneResolver.ResolveAsync(c,input.MemberCode!,ct):null;
            return await ShopPos.QuoteClaimedCouponAsync(db,input,ct,person);
        }));
        group.MapPost("/quote",async Task<IResult>(HttpContext c)=>await Run(c,false,async(db,actor,owner,ct)=>
            await ShopPos.PrepareCustomerCheckoutAsync(db,actor,owner,mode,await ShopProcurementEndpoints.BodyAsync<PosCustomerCheckoutInput>(c,ct,"收银核对"),ct,
                (code,token)=>ShopPosPhoneResolver.ResolveAsync(c,code,token),preview:true)));
        group.MapPost("/coupons/campaigns", async Task<IResult> (HttpContext c) => await Run(c, true, async (db, actor, _, ct) =>
            await ShopPos.CreateCouponCampaignAsync(db, actor, mode, Key(c),
                await ShopProcurementEndpoints.BodyAsync<PosCouponCampaign>(c, ct, "领券活动"), ct)));
        group.MapGet("/coupons/{code}", (HttpContext c, string code) => Run(c, false, (db, _, _, ct) => ShopPos.QuoteCouponAsync(db, code, ct)));
        group.MapPost("/coupons", async Task<IResult> (HttpContext c) => await Run(c, false, async (db, actor, _, ct) =>
            await ShopPos.IssueCouponAsync(db, actor, mode, Key(c),
                await ShopProcurementEndpoints.BodyAsync<PosCouponInput>(c, ct, "优惠券"), ct), permission: ShopStaffAuthorization.PriceOverride));
        group.MapGet("/terminals", async Task<IResult> (HttpContext c) => await Run(c, false, (db, _, _, ct) => ShopPos.TerminalsAsync(db, mode, ct)));
        group.MapPost("/terminals", async Task<IResult> (HttpContext c) => await Run(c, true, async (db, actor, _, ct) =>
            await ShopPos.RegisterAsync(db, actor, mode, Key(c),
                await ShopProcurementEndpoints.BodyAsync<PosTerminalInput>(c, ct, "POS 终端"), ct)));
        group.MapPost("/shifts", async Task<IResult> (HttpContext c) => await Run(c, false, async (db, actor, _, ct) =>
            await ShopPos.OpenAsync(db, actor, mode, Key(c),
                await ShopProcurementEndpoints.BodyAsync<PosOpenShift>(c, ct, "开班"), ct)));
        group.MapPost("/shifts/{id:long}/close", (HttpContext c, long id) => Run(c, false, async (db, actor, owner, ct) =>
            await ShopPos.CloseAsync(db, actor, owner, mode, Key(c), id,
                await ShopProcurementEndpoints.BodyAsync<PosCloseShift>(c, ct, "关班"), ct), permission: ShopStaffAuthorization.Close));
        group.MapPost("/shifts/{id:long}/handover", (HttpContext c, long id) => Run(c, false, async (db, actor, owner, ct) =>
            await ShopPos.HandoverAsync(db, actor, owner, mode, Key(c), id,
                await ShopProcurementEndpoints.BodyAsync<PosShiftHandover>(c, ct, "交接班"), ct), permission: ShopStaffAuthorization.Close));
        group.MapGet("/day-cut", async Task<IResult> (HttpContext c) =>
            await Run(c, false, (db, _, _, ct) => ShopPos.DayCutAsync(db, ct), permission: ShopStaffAuthorization.Close));
        group.MapPut("/day-cut", async Task<IResult> (HttpContext c) => await Run(c, true, async (db, actor, _, ct) =>
            await ShopPos.SetDayCutAsync(db, actor, mode, Key(c),
                await ShopProcurementEndpoints.BodyAsync<PosDayCutChange>(c, ct, "日切时间"), ct), permission: ShopStaffAuthorization.Close));
        group.MapPost("/days/{day}", (HttpContext c, DateOnly day) => Run(c, false, (db, actor, _, ct) =>
            ShopPos.CloseDayAsync(db, actor, mode, Key(c), day, ct), permission: ShopStaffAuthorization.Close));
        group.MapGet("/days/{day}", (HttpContext c, DateOnly day) => Run(c, false, (db, _, _, ct) =>
            ShopPos.ReadDayAsync(db, day, ct), permission: ShopStaffAuthorization.Close));
        group.MapGet("/days/{day}/csv", (HttpContext c, DateOnly day) => Run(c, false, async (db, _, _, ct) =>
        {
            var report = await ShopPos.ReadDayAsync(db, day, ct);
            var csv = new System.Text.StringBuilder("BusinessDay,Shifts,LegacyShifts,Method,Orders,Sales,Returns,Refunds,Net,Difference\r\n");
            foreach (var row in report.Tenders)
                csv.Append(FormattableString.Invariant($"{day:yyyy-MM-dd},{report.Shifts},{report.LegacyShifts},{row.Method},{row.Orders},{row.Sales:0.0000},{row.Returns},{row.Refunds:0.0000},{row.Net:0.0000},{row.Difference:0.0000}\r\n"));
            return Results.File(System.Text.Encoding.UTF8.GetBytes(csv.ToString()), "text/csv; charset=utf-8", $"pos-day-{day:yyyy-MM-dd}.csv");
        }, permission: ShopStaffAuthorization.Close));
        group.MapPost("/shifts/{id:long}/qr-reconcile", (HttpContext c, long id) => Run(c, false, async (db, actor, owner, ct) =>
            await ShopPos.ReconcileQrAsync(db, actor, owner, mode, Key(c), id,
                await ShopProcurementEndpoints.BodyAsync<PosQrReconcile>(c, ct, "扫码对账"), ct), permission: ShopStaffAuthorization.Close));
        group.MapPost("/sales", async Task<IResult> (HttpContext c) => await Run(c, false, async (db, actor, owner, ct) =>
        {
            var configuration = c.RequestServices.GetRequiredService<IConfiguration>();
            var sale = await ShopProcurementEndpoints.BodyAsync<PosSaleInput>(c, ct, "POS 销售");
            var key = Key(c);
            var log = c.RequestServices.GetRequiredService<ILoggerFactory>().CreateLogger("Shop.Pos.Sync");
            var terminalValid = sale.TerminalId is > 0 || sale.TerminalKey is { } terminalKey && terminalKey != Guid.Empty;
            if ((sale.TerminalId.HasValue || sale.TerminalKey.HasValue) &&
                (!terminalValid || sale.Scope is null || key != sale.SaleKey.ToString("N")))
                throw new ShopOperationException("终端现金单的店铺、终端或幂等键无效。", 400, "validation_error");
            if (sale.Scope is { } scope && scope != await SaleScopeAsync(db, actor, ct))
                throw new ShopOperationException("此单属于其他店铺或收银员。", 403, "forbidden");
            if (sale.Lines?.Any(line => line?.OverridePrice is not null) == true &&
                !(await ShopStaffAuthorization.PosPermissionsAsync(db, actor, owner ? "Owner" : "Cashier", ct))
                    .Contains(ShopStaffAuthorization.PriceOverride))
            {
                await ShopStaffAuthorization.AuditPosDeniedAsync(db, actor, actor, ShopStaffAuthorization.PriceOverride, Route(c), ct);
                throw new ShopOperationException("当前收银员没有改价权限。", 403, "forbidden");
            }
            try
            {
                return await ShopPos.SellAsync(db, actor, owner, mode, key, sale,
                    configuration.GetValue<bool>("Pos:SandboxEnabled"), token => CheckOnlineAsync(configuration, token), ct,
                    resolvePhone: (phone, token) => ShopPosPhoneResolver.ResolveAsync(c, phone, token),
                    onReplay: () => log.LogInformation("Replayed POS sale {SaleKey} from terminal {TerminalId}", sale.SaleKey, sale.TerminalId));
            }
            catch (ShopOperationException error) when (error.StatusCode == 409)
            {
                log.LogInformation("POS sale {SaleKey} from terminal {TerminalId} conflicted: {ProblemType}", sale.SaleKey, sale.TerminalId, error.Type);
                throw;
            }
        }));
        group.MapPost("/sales/{id:long}/returns", (HttpContext c, long id) => Run(c, false, async (db, actor, owner, ct) =>
            await ShopPos.RefundAsync(db, actor, owner, mode, Key(c), id,
                await ShopProcurementEndpoints.BodyAsync<PosRefundInput>(c, ct, "POS 退货"),
                token => CheckOnlineAsync(c.RequestServices.GetRequiredService<IConfiguration>(), token), ct), permission: ShopStaffAuthorization.Refund));
        group.MapGet("/sales/{id:long}/receipt", (HttpContext c, long id) =>
            Run(c, false, (db, _, _, ct) => ShopPos.ReceiptAsync(db, id, mode, null, ct)));
        group.MapPost("/sales/{id:long}/electronic-receipt/revoke", (HttpContext c,long id) =>
            Run(c,true,async(db,actor,_,ct)=>
            {
                await ShopPos.RevokeElectronicReceiptAsync(db,actor,mode,id,ct);
                return Results.NoContent();
            }));
        group.MapPut("/sales/{id:long}/invoice-request/status", (HttpContext c, long id) =>
            Run(c, true, async (db, actor, _, ct) =>
                await ShopPos.RecordInvoiceStatusAsync(db, actor, mode, id,
                    await ShopProcurementEndpoints.BodyAsync<ElectronicInvoiceStatus>(c, ct, "发票申请状态"), ct)));
        group.MapGet("/sales/{id:long}/receipt.pdf", (HttpContext c, long id) =>
            Run(c, false, async (db, _, _, ct) =>
            {
                var receipt = await ShopPos.ReceiptAsync(db, id, mode, null, ct);
                using var pdf = new MemoryStream();
                var rows = receipt.Lines.Select(line => new object?[] { line.ProductName, $"{line.Quantity:0.####}", line.UnitPrice, line.Discount, line.Amount }).ToList();
                if (receipt.Reference is { } reference)
                    rows.Add([$"手工扫码到账参考号 {reference}", null, null, null, null]);
                PdfReportWriter.Write(pdf, new ReportDocument("门店零售小票", receipt.ReceiptNumber, receipt.CreatedOnUtc,
                    ["商品", "数量", "单价", "优惠", "金额"], rows.Count, rows,
                    [new("优惠", receipt.Discount), new("税额", receipt.Tax), new("实收", receipt.Received),
                        new("找零", receipt.ChangeDue), new("合计", receipt.Amount)]), receipt.ShopName, ct, receipt.ClaimCode);
                return Results.File(pdf.ToArray(), "application/pdf", receipt.ReceiptNumber + ".pdf");
            }));
        var staff = routes.MapGroup("/api/shops/{id:int}/staff").RequireAuthorization();
        if (hosted)
            ShopOperationsEndpoints.AddHostedMetadata(staff);
        staff.MapGet("/permissions", (HttpContext c, int id) => Run(c, true, async (db, actor, _, ct) =>
        {
            await RequireShopAsync(db, id, actor, actor, c, ct);
            return await ShopStaffAuthorization.ListPosStaffAsync(db, actor, ct);
        }, permission: "staff.permissions"));
        staff.MapPut("/{userId:guid}/permissions", (HttpContext c, int id, Guid userId) => Run(c, true, async (db, actor, _, ct) =>
        {
            await RequireShopAsync(db, id, actor, userId, c, ct);
            var change = await ShopProcurementEndpoints.BodyAsync<PosStaffPermissionChange>(c, ct, "店员权限");
            return await ShopStaffAuthorization.SetPosPermissionsAsync(db, id, actor, userId, change.Permissions, ct);
        }, permission: "staff.permissions"));

        return group;

        void MapQrToggle(string route, bool setDefault) =>
            group.MapPost("/payment-qrs/{id:long}/" + route, (HttpContext c, long id) =>
                Run(c, true, async (db, actor, _, ct) => await ShopPosQr.ToggleAsync(db, actor, id, setDefault,
                    await ShopProcurementEndpoints.BodyAsync<PosQrState>(c, ct, "收款码状态"), ct)));

        async Task<IResult> Run<T>(HttpContext context, bool ownerOnly,
            Func<NpgsqlConnection, Guid, bool, CancellationToken, Task<T>> action, bool reportRead = false, string? permission = null)
        {
            context.Response.Headers.CacheControl = "no-store";
            if (!Guid.TryParse(context.User.FindFirst("global_person_id")?.Value, out var actor) || actor == Guid.Empty)
                return Forbidden();

            var ct = context.RequestAborted;
            try
            {
                await using var db = await repository(context).OpenAsync(ct);
                var role = await ShopStaffAuthorization.GetRoleAsync(db, actor, ct, exposeCashier: true);
                var reportReader = reportRead && role is ("Viewer" or "Accountant");
                if ((!reportReader && !ShopStaffAuthorization.CanUsePos(role)) || (ownerOnly && role != "Owner") ||
                    (permission is not null and not "staff.permissions" &&
                        !(await ShopStaffAuthorization.PosPermissionsAsync(db, actor, role, ct)).Contains(permission)))
                {
                    var target = Guid.TryParse(context.Request.RouteValues["userId"]?.ToString(), out var userId) ? userId : actor;
                    await ShopStaffAuthorization.AuditPosDeniedAsync(db, actor, target, permission ?? ShopStaffAuthorization.Cashier, Route(context), ct);
                    return Forbidden();
                }
                var result = await action(db, actor, role == "Owner" || reportReader, ct);
                return result is IResult response ? response : Results.Ok(result);
            }
            catch (ShopOperationException error)
            {
                return Results.Problem(detail: error.Message, statusCode: error.StatusCode, type: error.Type);
            }
            catch (PostgresException error) when (error.MessageText == "insufficient_stock")
            {
                return Results.Problem(detail: "可用库存不足。", statusCode: 409, type: "insufficient_stock");
            }
            catch (NpgsqlException error) when (error.IsTransient && !ct.IsCancellationRequested)
            {
                return Results.Problem(detail: "POS 服务暂时不可用。", statusCode: 503, type: "platform_unavailable");
            }
        }
    }

    private static async Task RequireShopAsync(NpgsqlConnection db, int id, Guid actor, Guid target, HttpContext context, CancellationToken ct)
    {
        if (id == (await SaleScopeAsync(db, actor, ct)).ShopId)
            return;
        await ShopStaffAuthorization.AuditPosDeniedAsync(db, actor, target, "staff.permissions", Route(context), ct, id);
        throw new ShopOperationException("无权管理其他店铺的权限。", 403, "forbidden");
    }

    private static string Route(HttpContext context) =>
        $"{context.Request.Method} {(context.GetEndpoint() as RouteEndpoint)?.RoutePattern.RawText}";

    private static string Key(HttpContext context) =>
        ShopProcurementEndpoints.Key(context) is { Length: > 0 and <= 160 } key && !string.IsNullOrWhiteSpace(key)
            ? key : throw new ShopOperationException("需要有效的 Idempotency-Key。", 400, "validation_error");

    private static async Task<PosSaleScope> SaleScopeAsync(NpgsqlConnection db, Guid actor, CancellationToken ct)
    {
        var shopId = await db.QuerySingleAsync<int>(new CommandDefinition(
            "SELECT GlobalShopId FROM dbo.ShopInstance WHERE Id=1", cancellationToken: ct));
        return new(shopId, actor);
    }

    private static IResult Forbidden() =>
        Results.Problem(detail: "当前店铺角色无权执行 POS 操作。", statusCode: 403, type: "forbidden");

    private static async Task<bool> CheckOnlineAsync(IConfiguration configuration, CancellationToken ct)
    {
        if (!Uri.TryCreate(configuration["Pos:ConnectivityProbeUrl"], UriKind.Absolute, out var uri) ||
            uri.Scheme != Uri.UriSchemeHttps)
            return false;

        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, uri);
            using var response = await ConnectivityClient.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct);
            return response.IsSuccessStatusCode;
        }
        catch (HttpRequestException)
        {
            return false;
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            return false;
        }
    }
}
