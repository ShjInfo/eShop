using Dapper;
using Npgsql;

namespace eShop.PlatformAdmin.API;

internal sealed record MaintenanceChargeInput(string Kind,string Description,int Quantity,decimal UnitPrice);

public sealed partial class HostedShopCommerce
{
    private static string MaintenanceListingTerms(OccasionQuoteView quote)
    {
        var scheduled=quote.Lines.Select(line=>
            $"{line.Terms.Split('\n',2)[0]} · 基础费分摊 ¥{line.UnitPrice:F2}\n"
            +$"预约（北京时间）：{line.StartsAt.AddHours(8):yyyy-MM-dd HH:mm}–{line.EndsAt.AddHours(8):yyyy-MM-dd HH:mm}");
        var instructions=string.Join('\n',quote.Lines[0].Terms.Split('\n').Skip(2));
        var renewal=quote.Maintenance?.PreviousOrderKey is not null?"续单须另行确认并付款，上月退款按原单独立处理。\n":"";
        return $"月度基础费 ¥{quote.Total:F2}\n"
            +$"服务月结束（北京时间）：{quote.DueAt.AddHours(8):yyyy-MM-dd HH:mm}\n\n"
            +string.Join("\n\n",scheduled)+$"\n\n{instructions}\n{renewal}每次巡检由客户验收。漏检按成交分摊退款。"
            +"\n从客户有效报障起计连续时长，至本单获派人员首次给出处理安排停止。超时记录随报障保留。";
    }

    private static readonly TimeSpan MaintenanceOffset=TimeSpan.FromHours(8);

    private static OccasionLine[] ValidateMaintenancePeriod(SampleDraft draft,OccasionQuoteInput input,OccasionLine[] lines)
    {
        if(input.MaintenancePeriodStart is not {} periodStart || periodStart.UtcDateTime.Year==9999 && periodStart.UtcDateTime.Month==12
            || periodStart.ToOffset(MaintenanceOffset).Year==9999 && periodStart.ToOffset(MaintenanceOffset).Month==12
            || input.DueAt.UtcDateTime!=periodStart.ToOffset(MaintenanceOffset).AddMonths(1).UtcDateTime
            || SampleCount(draft,"months")!=1 || SampleCount(draft,"response_hours")<=0 || lines.Length!=SampleCount(draft,"visits")
            || lines.Any(line=>line.StartsAt<periodStart.UtcDateTime))
            throw OccasionConflict("请按草稿核对服务月、月内巡检档期与约定次数。");
        var scheduled=lines.OrderBy(line=>line.StartsAt).ThenBy(line=>line.LineKey).ToArray();
        var total=SamplePrice(draft,"monthly_fee");
        var share=decimal.Truncate(total*100/scheduled.Length)/100;
        var last=total-share*(scheduled.Length-1);
        if(share<=0 || scheduled.Where((line,index)=>line.UnitPrice!=(index==scheduled.Length-1?last:share)).Any())
            throw OccasionConflict("巡检须按基础费均摊到分，尾差计入原最后一次；维修与配件须另行报价。");
        return scheduled.Select((line,index)=>line with
        {
            Terms=$"本月第 {index+1} 次 / {line.Terms}\n服务月：{periodStart.UtcDateTime:O} 至 {input.DueAt.UtcDateTime:O}\n范围：{draft.Fields["scope"]}\n"
                +$"约定故障响应：{draft.Fields["response_hours"]} 小时内\n加项报价：{draft.Fields["parts"]}\n月度验收：{draft.Fields["delivery"]}"
        }).ToArray();
    }

    private static OccasionLine[] BuildMaintenanceCharges(SampleServiceSupplementInput input,string terms,Guid actor,DateTimeOffset start)
    {
        var charges=input.MaintenanceCharges;
        if(charges is not {Length:>=1 and <=2} || charges.Any(charge=>charge is null
            || charge.Kind is not ("MaintenanceLabor" or "MaintenancePart") || charge.Quantity is <1 or >100 || !ReferralPrice(charge.UnitPrice))
            || charges.Select(charge=>charge.Kind).Distinct().Count()!=charges.Length
            || charges.Sum(charge=>charge.Quantity*charge.UnitPrice)!=input.Amount)
            throw OccasionConflict("请分别填写维修人工与配件的数量、单价，并核对追加报价合计。");
        return charges.Select(charge=>new OccasionLine(Guid.NewGuid(),charge.Kind,
            $"{terms} / {CleaningText(charge.Description,200)}",actor,start.UtcDateTime,
            start.AddMinutes(1).UtcDateTime,charge.Quantity,charge.UnitPrice,null)).ToArray();
    }

    private static async Task RequireMaintenanceWorkChargesAsync(NpgsqlConnection db,NpgsqlTransaction tx,
        SampleSupplement? supplement,Guid[]? reported,CancellationToken ct)
    {
        var lines=supplement?.Id is {} id
            ? (await db.QueryAsync<Guid>(new CommandDefinition("""
                SELECT LineKey FROM dbo.OccasionOrderLine WHERE OrderId=@id
                """,new{id},tx,cancellationToken:ct))).ToArray()
            : [];
        var provided=reported??[];
        if(lines.Length!=provided.Length || !lines.ToHashSet().SetEquals(provided))
            throw OccasionConflict("施工须关联本次已付的人工和配件明细；没有成交的加项不能登记。");
    }
}
