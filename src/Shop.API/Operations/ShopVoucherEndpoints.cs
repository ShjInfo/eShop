using System.Globalization;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;

namespace eShop.Shop.API;

internal static class ShopVoucherEndpoints
{
    internal static void MapShopVouchers(this RouteGroupBuilder group, Func<HttpContext, ShopOperationsRepository> repository)
    {
        group.MapGet("/vouchers", async Task<IResult> (HttpContext context) =>
            await ShopAccountingEndpoints.ExecuteAsync(context, repository, false, (db, _, ct) =>
            {
                var query = context.Request.Query;
                return ShopVouchers.ListAsync(db, Date(query, "from"), Date(query, "to"),
                    ShopProcurementEndpoints.QueryNumber<int>(query, "status"), query["sourceType"].FirstOrDefault(),
                    ShopProcurementEndpoints.QueryNumber<int>(query, "pageIndex") ?? 0,
                    ShopProcurementEndpoints.QueryNumber<int>(query, "pageSize") ?? 20, ct);
            }));
        group.MapGet("/vouchers/{key:guid}", (HttpContext context, Guid key) =>
            ShopAccountingEndpoints.ExecuteAsync(context, repository, false, (db, _, ct) => ShopVouchers.DetailAsync(db, key, ct)));
        group.MapGet("/vouchers/{key:guid}/documents/{document:guid}", (HttpContext context, Guid key, Guid document) =>
            ShopAccountingEndpoints.ExecuteAsync(context, repository, false, (db, _, ct) => ShopVouchers.DocumentAsync(db, key, document, ct)));
        group.MapPost("/vouchers/{key:guid}/documents", (HttpContext context, Guid key) =>
            ShopAccountingEndpoints.ExecuteAsync(context, repository, true, async (db, actor, ct) =>
                await ShopVouchers.AddDocumentAsync(db, actor, key,
                    await ShopProcurementEndpoints.BodyAsync<ShopVoucherDocumentUpload>(context, ct, "原单资料"), ct)));
        group.MapGet("/vouchers/{key:guid}/corrections",(HttpContext context,Guid key)=>
            ShopAccountingEndpoints.ExecuteAsync(context,repository,false,(db,_,ct)=>ShopVouchers.CorrectionsAsync(db,key,ct)));
        group.MapGet("/voucher-corrections/policy",async Task<IResult> (HttpContext context)=>
            await ShopAccountingEndpoints.ExecuteAsync(context,repository,false,async(db,_,ct)=>
                context.RequestServices.GetService<IShopVoucherCorrectionControl>() is {} control
                    ?await control.PolicyAsync(db,null,ct):new ShopVoucherCorrectionPolicy(false,false,"Independent","本部署尚未接入平台双重留痕，须独立复核。")));
        group.MapPost("/voucher-corrections",async Task<IResult> (HttpContext context)=>
            await ShopAccountingEndpoints.ExecuteAsync(context,repository,true,async(db,actor,ct)=>await ShopVouchers.SubmitCorrectionAsync(db,actor,
                await ShopProcurementEndpoints.BodyAsync<ShopVoucherCorrectionSubmit>(context,ct,"前账科目更正"),ct,context.RequestServices.GetService<IShopVoucherCorrectionControl>())));
        group.MapPost("/voucher-corrections/{key:guid}/review",(HttpContext context,Guid key)=>
            ShopAccountingEndpoints.ExecuteAsync(context,repository,true,async(db,actor,ct)=>await ShopVouchers.ReviewCorrectionAsync(db,actor,key,
                await ShopProcurementEndpoints.BodyAsync<ShopVoucherCorrectionReview>(context,ct,"更正复核"),ct,context.RequestServices.GetService<IShopVoucherCorrectionControl>())));
        group.MapPost("/voucher-corrections/{key:guid}/post",(HttpContext context,Guid key)=>
            ShopAccountingEndpoints.ExecuteAsync(context,repository,true,async(db,actor,ct)=>await ShopVouchers.PostCorrectionAsync(db,actor,key,
                await ShopProcurementEndpoints.BodyAsync<ShopVoucherCorrectionPost>(context,ct,"更正入账"),ct,context.RequestServices.GetService<IShopVoucherCorrectionControl>()),ownerOnly:true));
        group.MapPost("/vouchers", async Task<IResult> (HttpContext context) =>
            await ShopAccountingEndpoints.ExecuteAsync(context, repository, true, async (db, actor, ct) =>
                await ShopVouchers.DraftAsync(db, actor, await ShopProcurementEndpoints.BodyAsync<ShopVoucherDraft>(context, ct, "凭证"), ct)));
        group.MapPost("/vouchers/{key:guid}/post", (HttpContext context, Guid key) =>
            ShopAccountingEndpoints.ExecuteAsync(context, repository, true, (db, actor, ct) =>
                ShopVouchers.PostDraftAsync(db, actor, key, Key(context), ct)));
        group.MapPost("/vouchers/{key:guid}/reverse", (HttpContext context, Guid key) =>
            ShopAccountingEndpoints.ExecuteAsync(context, repository, true, async (db, actor, ct) =>
                await ShopVouchers.ReverseAsync(db, actor, key, Key(context),
                    await ShopProcurementEndpoints.BodyAsync<ShopVoucherReversal>(context, ct, "红冲"), ct)));
    }

    private static string Key(HttpContext context) =>
        ShopProcurementEndpoints.Key(context) ?? throw ShopProcurement.Invalid("请提供 Idempotency-Key。");

    private static DateOnly? Date(IQueryCollection query, string name)
    {
        if (!query.TryGetValue(name, out var value))
            return null;
        if (value.Count != 1 || !DateOnly.TryParseExact(value[0], "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var parsed))
            throw ShopProcurement.Invalid("凭证日期格式无效。");
        return parsed;
    }
}
