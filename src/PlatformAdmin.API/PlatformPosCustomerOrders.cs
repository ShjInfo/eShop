using System.Collections.Concurrent;
using System.Globalization;
using System.Text.Json;
using eShop.SelfHosting;
using eShop.Shop.API;

namespace eShop.PlatformAdmin.API;

internal static class PlatformPosCustomerOrders
{
    private static readonly JsonSerializerOptions WebJson = new(JsonSerializerDefaults.Web);

    internal static void MapPlatformPosCustomerOrders(this WebApplication app)
    {
        var group = app.MapGroup("/api/pos-orders").RequireAuthorization("ShopApplicant");
        group.AddEndpointFilter(async (call, next) =>
        {
            var c = call.HttpContext;
            c.Response.Headers.CacheControl = "no-store";
            if (PosCustomerEndpoints.Customer(c) is null) return Results.Forbid();
            try
            {
                if (await PlatformMessageAccess.CheckAsync(c) is { } denied) return denied;
                return await next(call);
            }
            catch (ShopOperationException error) { return Results.Problem(error.Message, statusCode: error.StatusCode, type: error.Type); }
            catch (ShopRegistrationException error) { return Results.Problem(error.Message, statusCode: error.StatusCode); }
            catch (Exception error) when (IsUnavailable(error, c.RequestAborted))
            { return Results.Problem("店铺订单暂不可用，请稍后重试。", statusCode: 503); }
        });
        group.MapPost("/member-code",async Task<IResult>(HttpContext c)=>await ForwardMemberAsync(c,"code",HttpMethod.Post));
        group.MapGet("/member-inbox",async Task<IResult>(HttpContext c)=>await ForwardMemberAsync(c,"inbox",HttpMethod.Get));
        group.MapGet("/consumption-calendar", ReadConsumptionCalendarAsync);
        group.MapGet("", async (HttpContext c, DateTimeOffset? before, Guid? beforeKey, int? beforeShop,
            PlatformAdminRepository repo, HostedShopRuntime runtime, CancellationToken ct) =>
        {
            if (before.HasValue != beforeKey.HasValue || before.HasValue != beforeShop.HasValue)
                return Results.BadRequest();
            const int take = 30;
            var rows = new ConcurrentBag<PosCustomerOrderRow>();
            var unavailable = 0;
            var shops = (await repo.GetManagedShopsAsync(null, ct)).Where(HasOrderHistory);
            await Parallel.ForEachAsync(shops, new ParallelOptions { CancellationToken = ct, MaxDegreeOfParallelism = 6 }, async (shop, token) =>
            {
                try
                {
                    PosCustomerOrderRow[] result;
                    if (shop.HostingMode == "self")
                    {
                        var query = before is { } at
                            ? FormattableString.Invariant($"&before={Uri.EscapeDataString(at.ToString("O", CultureInfo.InvariantCulture))}&beforeKey={beforeKey:D}&beforeShop={beforeShop}") : "";
                        var reply = await ForwardAsync(c, shop.Id, "GET", $"/orders?take={take + 1}{query}", null, token);
                        if (reply.Status != 200) { Interlocked.Increment(ref unavailable); return; }
                        result = JsonSerializer.Deserialize<PosCustomerOrderRow[]>(reply.Body, WebJson) ?? [];
                    }
                    else
                    {
                        await using var db = await HistoryRepositoryAsync(runtime, shop.Id, token);
                        result = await ShopPos.CustomerOrdersAsync(db, PosCustomerEndpoints.Customer(c)!.Value, before,
                            beforeKey ?? Guid.Empty, beforeShop ?? 0, take + 1, token);
                    }
                    foreach (var row in result.Where(x => x.ShopId == shop.Id)) rows.Add(row);
                }
                catch (Exception error) when (IsUnavailable(error, token)) { Interlocked.Increment(ref unavailable); }
            });
            var ordered = rows.OrderByDescending(row => row.CreatedOnUtc).ThenByDescending(row => row.SaleKey)
                .ThenByDescending(row => row.ShopId).Take(take + 1).ToArray();
            return Results.Ok(new PosCustomerOrderPage(ordered.Take(take).ToArray(), unavailable, ordered.Length > take));
        }).Produces<PosCustomerOrderPage>();
        group.MapGet("/{shopId:int}/{key:guid}", async (int shopId, Guid key, HttpContext c,
            PlatformAdminRepository repo, HostedShopRuntime runtime, CancellationToken ct) =>
        {
            var shop = await FindAsync(repo, shopId, ct);
            if (shop.HostingMode == "self")
                return Reply(await ForwardAsync(c, shopId, "GET", $"/orders/{key:D}", null, ct));
            await using var db = await HistoryRepositoryAsync(runtime, shopId, ct);
            return await ShopPos.CustomerOrderAsync(db, PosCustomerEndpoints.Customer(c)!.Value, key, ct) is { } order
                ? Results.Ok(order) : Results.NotFound();
        });
        group.MapPost("/{shopId:int}/claim", async (int shopId, PosOrderClaim input, HttpContext c,
            PlatformAdminRepository repo, HostedShopRuntime runtime, CancellationToken ct) =>
        {
            var shop = await FindAsync(repo, shopId, ct);
            if (shop.HostingMode == "self")
                return Reply(await ForwardAsync(c, shopId, "POST", "/claim", input, ct));
            await using var db = await HistoryRepositoryAsync(runtime, shopId, ct);
            return Results.Ok(await ShopPos.ClaimCustomerOrderAsync(db, PosCustomerEndpoints.Customer(c)!.Value, input.Code, ct));
        });
        group.MapPost("/{shopId:int}/member", async (int shopId, HttpContext c,
            PlatformAdminRepository repo, HostedShopRuntime runtime, CancellationToken ct) =>
        {
            var shop = await FindAsync(repo, shopId, ct);
            if (shop.HostingMode == "self")
                return Reply(await ForwardAsync(c, shopId, "POST", "/member", null, ct));
            await using var db = await HistoryRepositoryAsync(runtime, shopId, ct);
            return Results.Ok(await ShopPos.EnrollPosMemberAsync(db, PosCustomerEndpoints.Customer(c)!.Value, ct));
        });
        group.MapGet("/{shopId:int}/checkouts",async(int shopId,HttpContext c,PlatformAdminRepository repo,HostedShopRuntime runtime,CancellationToken ct)=>
        {
            var shop=await FindAsync(repo,shopId,ct);
            if(shop.HostingMode=="self")return Reply(await ForwardAsync(c,shopId,"GET","/checkouts",null,ct));
            await using var db=await HistoryRepositoryAsync(runtime,shopId,ct);
            return Results.Ok(await ShopPos.CustomerCheckoutsAsync(db,PosCustomerEndpoints.Customer(c)!.Value,ct));
        });
        group.MapGet("/{shopId:int}/member-plan",async(int shopId,HttpContext c,PlatformAdminRepository repo,HostedShopRuntime runtime,CancellationToken ct)=>
        {
            var shop=await FindAsync(repo,shopId,ct);
            if(shop.HostingMode=="self")return Reply(await ForwardAsync(c,shopId,"GET","/member-plan",null,ct));
            await using var db=await HistoryRepositoryAsync(runtime,shopId,ct);return Results.Ok(await ShopPos.MemberConsumptionPlanAsync(db,false,ct));
        });
        group.MapGet("/{shopId:int}/consumption-history",async(int shopId,HttpContext c,PlatformAdminRepository repo,HostedShopRuntime runtime,CancellationToken ct,int page=0,int size=20)=>
        {
            if(page<0||page>100000||size is <1 or >50)return Results.BadRequest();
            var shop=await FindAsync(repo,shopId,ct);
            if(shop.HostingMode=="self")return Reply(await ForwardAsync(c,shopId,"GET",$"/consumption-history?page={page}&size={size}",null,ct));
            await using var db=await HistoryRepositoryAsync(runtime,shopId,ct);
            return Results.Ok(await ShopPos.CustomerConsumptionAsync(db,PosCustomerEndpoints.Customer(c)!.Value,page,size,ct));
        });
        group.MapPost("/{shopId:int}/checkouts/{key:guid}/decision",async(int shopId,Guid key,PosCheckoutDecision input,
            HttpContext c,PlatformAdminRepository repo,HostedShopRuntime runtime,CancellationToken ct)=>
        {
            var shop=await FindAsync(repo,shopId,ct);
            if(shop.HostingMode=="self")return Reply(await ForwardAsync(c,shopId,"POST",$"/checkouts/{key:D}/decision",input,ct));
            await using var db=await HistoryRepositoryAsync(runtime,shopId,ct);
            return Results.Ok(await ShopPos.DecideCustomerCheckoutAsync(db,key,PosCustomerEndpoints.Customer(c)!.Value,input.Confirm,ct));
        });
        group.MapPost("/{shopId:int}/checkouts/{key:guid}/payment-report",async(int shopId,Guid key,PosCheckoutPaymentReport input,
            HttpContext c,PlatformAdminRepository repo,HostedShopRuntime runtime,CancellationToken ct)=>
        {
            var shop=await FindAsync(repo,shopId,ct);
            if(shop.HostingMode=="self")return Reply(await ForwardAsync(c,shopId,"POST",$"/checkouts/{key:D}/payment-report",input,ct));
            await using var db=await HistoryRepositoryAsync(runtime,shopId,ct);
            return Results.Ok(await ShopPos.ReportCustomerPaymentAsync(db,key,PosCustomerEndpoints.Customer(c)!.Value,input,ct));
        });
        group.MapPut("/{shopId:int}/{key:guid}/products/{productId:long}/review",
            async (int shopId, Guid key, long productId, PosCustomerReview input, HttpContext c,
                PlatformAdminRepository repo, HostedShopRuntime runtime, CancellationToken ct) =>
            {
                var shop = await FindAsync(repo, shopId, ct);
                if (shop.HostingMode == "self")
                    return Reply(await ForwardAsync(c, shopId, "PUT", $"/orders/{key:D}/products/{productId}/review", input, ct));
                await using var db = await HistoryRepositoryAsync(runtime, shopId, ct);
                await ShopPos.SavePosCustomerReviewAsync(db, PosCustomerEndpoints.Customer(c)!.Value, key, productId, input, ct);
                return Results.NoContent();
            });
    }

    private static bool HasOrderHistory(ManagedShop shop) => shop.HostingMode == "self"
        ? shop.ApplicationStatus == 2 && !shop.IsDisabled
        : shop.DatabaseName is not null && shop.DatabaseProvisioningStatus == 2;

    private static async Task<IResult> ReadConsumptionCalendarAsync(HttpContext context, DateOnly? month, IConfiguration settings,
        PlatformAdminRepository repository, HostedShopRuntime runtime, CancellationToken ct)
    {
        if (!settings.GetValue<bool>("PlatformConsumption:Enabled"))
            return Results.Ok(new PlatformConsumptionMonth(false, []));
        if (month is not { } requested) return Results.Ok(new PlatformConsumptionMonth(true, []));
        if (!ShopPlatformConsumption.IsMonth(requested)) return Results.BadRequest();

        var person = PosCustomerEndpoints.Customer(context)!.Value;
        var rows = new ConcurrentBag<PlatformConsumptionEntry>();
        var incomplete = 0;
        var configured = (settings["PlatformConsumption:ShopIds"] ?? "")
            .Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Select(value => int.TryParse(value, out var id) && id > 0 ? id : 0)
            .Where(id => id > 0)
            .Distinct()
            .ToArray();
        var pilotShops = configured.Length > 0
            ? configured
            : context.RequestServices.GetService<CommunityCaptainService>() is { } community
                ? await community.TradeReminderShopsAsync(context.User, ct) ?? []
                : [];
        if (pilotShops.Length == 0)
            return Results.Ok(new PlatformConsumptionMonth(true, []));
        var shops = (await repository.GetManagedShopsAsync(null, ct))
            .Where(shop => pilotShops.Contains(shop.Id))
            .Where(HasOrderHistory);
        await Parallel.ForEachAsync(shops, new ParallelOptions { CancellationToken = ct, MaxDegreeOfParallelism = 6 }, async (shop, token) =>
        {
            try
            {
                PlatformConsumptionMonth? result;
                if (shop.HostingMode == "self")
                {
                    var path = FormattableString.Invariant($"/consumption-calendar?month={requested:yyyy-MM-dd}");
                    var reply = await ForwardAsync(context, shop.Id, "GET", path, null, token);
                    result = reply.Status == 200 ? JsonSerializer.Deserialize<PlatformConsumptionMonth>(reply.Body, WebJson) : null;
                }
                else
                {
                    await using var db = new Npgsql.NpgsqlConnection(await runtime.HistoryConnectionAsync(shop.Id, token));
                    await db.OpenAsync(token);
                    result = await ShopPlatformConsumption.ReadAsync(db, person, requested, token);
                }
                if (result is not { Available: true } || result.Incomplete) Interlocked.Exchange(ref incomplete, 1);
                if (result is { Available: true })
                    foreach (var row in result.Entries) rows.Add(row);
            }
            catch (Exception error) when (IsUnavailable(error, token)) { Interlocked.Exchange(ref incomplete, 1); }
        });
        return Results.Ok(new PlatformConsumptionMonth(true, rows.OrderBy(row => row.Date).ThenBy(row => row.Shop, StringComparer.Ordinal)
            .ThenBy(row => row.OrderNumber, StringComparer.Ordinal).ThenBy(row => row.Refund).ThenBy(row => row.Amount).ToArray(), incomplete != 0));
    }

    private static async Task<IResult> ForwardMemberAsync(HttpContext c,string path,HttpMethod method)
    {
        var authority=c.RequestServices.GetRequiredService<IConfiguration>()["Identity:Url"]?.TrimEnd('/');
        if(string.IsNullOrWhiteSpace(authority))throw new ShopRegistrationException("平台会员服务暂不可用。",503);
        using var client=c.RequestServices.GetRequiredService<IHttpClientFactory>().CreateClient("PlatformMessageAccess");
        using var request=new HttpRequestMessage(method,$"{authority}/api/identity/account/platform-member/{path}");
        if(!System.Net.Http.Headers.AuthenticationHeaderValue.TryParse(c.Request.Headers.Authorization,out var auth))return Results.Unauthorized();
        request.Headers.Authorization=auth;
        using var budget=CancellationTokenSource.CreateLinkedTokenSource(c.RequestAborted);budget.CancelAfter(TimeSpan.FromSeconds(5));
        using var response=await client.SendAsync(request,budget.Token);
        return Results.Content(await response.Content.ReadAsStringAsync(budget.Token),"application/json",statusCode:(int)response.StatusCode);
    }

    private static async Task<ManagedShop> FindAsync(PlatformAdminRepository repo, int id, CancellationToken ct) =>
        (await repo.GetManagedShopsAsync(id, ct)).SingleOrDefault(HasOrderHistory)
        ?? throw new ShopRegistrationException("店铺订单暂不可用。", 404);

    private static async Task<Npgsql.NpgsqlConnection> HistoryRepositoryAsync(HostedShopRuntime runtime, int id, CancellationToken ct) =>
        await new ShopOperationsRepository(await runtime.HistoryConnectionAsync(id, ct)).OpenAsync(ct);

    private static async Task<AgentReply> ForwardAsync(HttpContext c, int shopId, string method,
        string path, object? input, CancellationToken ct)
    {
        using var budget = CancellationTokenSource.CreateLinkedTokenSource(ct);
        budget.CancelAfter(TimeSpan.FromSeconds(5));
        return await c.RequestServices.GetRequiredService<SelfHostedProxy>().ForwardAsync(shopId, new AgentJob(Guid.NewGuid(), method, "/api/shop/pos-customer" + path,
            c.Request.Headers.Authorization.ToString(), input is null ? null : "application/json",
            input is null ? [] : JsonSerializer.SerializeToUtf8Bytes(input, WebJson)), budget.Token);
    }

    private static IResult Reply(AgentReply reply) => reply.Status is 200 or 204
        ? reply.Status == 204 ? Results.NoContent() : Results.Bytes(reply.Body, "application/json")
        : Results.Problem("店铺暂无法完成该订单操作。", statusCode: reply.Status is 400 or 403 or 404 or 409 or 423 or 429 ? reply.Status : 503);

    private static bool IsUnavailable(Exception error, CancellationToken ct) =>
        error is Npgsql.NpgsqlException or InvalidDataException or IOException or TimeoutException or ShopRegistrationException or JsonException
            || error is OperationCanceledException && !ct.IsCancellationRequested;
}
