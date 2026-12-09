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
                    Integer(query, "status"), Value(query, "sourceType"),
                    Integer(query, "pageIndex") ?? 0, Integer(query, "pageSize") ?? 20,
                    Value(query, "keyword"), Value(query, "accountCode"),
                    Amount(query, "minAmount"), Amount(query, "maxAmount"), ct);
            }));
        group.MapGet("/vouchers/{key:guid}", (HttpContext context, Guid key) =>
            ShopAccountingEndpoints.ExecuteAsync(context, repository, false, (db, _, ct) => ShopVouchers.DetailAsync(db, key, ct)));
        group.MapGet("/vouchers/{key:guid}/print.pdf", (HttpContext context, Guid key) =>
            ShopAccountingEndpoints.ExecuteAsync(context, repository, false, async (db, actor, ct) =>
                Results.File(await ShopVouchers.PrintAsync(db, actor, key, ct), "application/pdf", $"voucher-{key:N}.pdf")));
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

    private static string? Value(IQueryCollection query, string name)
    {
        if (!query.TryGetValue(name, out var value))
            return null;
        if (value.Count != 1)
            throw ShopProcurement.Invalid($"凭证查询参数 {name} 只能提供一次。");
        return value[0];
    }

    private static int? Integer(IQueryCollection query, string name) =>
        Value(query, name) is not { } value ? null :
        int.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out var parsed) ? parsed :
        throw ShopProcurement.Invalid($"凭证查询参数 {name} 无效。");

    private static decimal? Amount(IQueryCollection query, string name)
    {
        if (Value(query, name) is not { } value)
            return null;
        var point = value.IndexOf('.');
        if ((point < 0 || value.Length - point <= 5) &&
            decimal.TryParse(value, NumberStyles.AllowLeadingSign | NumberStyles.AllowDecimalPoint,
                CultureInfo.InvariantCulture, out var parsed))
            return parsed;
        throw ShopProcurement.Invalid("金额应为非负数，最多四位小数，且不超过 100,000,000,000,000。");
    }

    private static DateOnly? Date(IQueryCollection query, string name)
    {
        if (!query.TryGetValue(name, out var value))
            return null;
        if (value.Count != 1 || !DateOnly.TryParseExact(value[0], "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var parsed))
            throw ShopProcurement.Invalid("凭证日期格式无效。");
        return parsed;
    }
}
