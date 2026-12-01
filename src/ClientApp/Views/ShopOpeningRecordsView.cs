using System.Text.Json;
using CommunityToolkit.Maui.Storage;
using eShop.ClientApp.Services.Help;
using eShop.ClientApp.Services.Shops;
using eShop.Shop.API;

namespace eShop.ClientApp.Views;

// Historical snapshot only: no draft, maintenance or inventory write actions.
public sealed class ShopOpeningRecordsView(ShopRegistrationService service,IShopService direct)
    :ShopFinancePage(service,direct,HelpKeys.InventoryOpening,"期初记录",paginated:false)
{
    protected override string NavigationSection=>"shop-finance-inventory";
    protected override bool CompactWorkspace=>true;
    protected override void ResetShop() { }
    protected override async Task LoadPageAsync(int page,CancellationToken ct)
    {
        var state=await Get<ShopCapabilitiesDto>("/capabilities",ct);
        Editor.Children.Add(Heading($"{CurrentOperationsShop.Name} · 期初记录"));
        if(!state.InventoryEnabled)
        {
            Editor.Children.Add(Text("本店尚未启用库存，暂无已生效的期初记录。请由店主完成开店设置。"));
            return;
        }
        var lines=await Get<ShopOpeningLine[]>("/inventory/opening/export?format=json",ct);
        var finance=Role=="Owner"?await Get<ShopOpeningFinancialRecord>("/inventory/opening/financial-record",ct):null;
        ct.ThrowIfCancellationRequested();
        Editor.Children.Add(Text("以下为启用库存时留存的期初快照。只供查看和导出，后续库存变动不会覆盖这份记录。"));
        Editor.Children.Add(Heading($"商品 {lines.Length} 项 · 实存 {lines.Sum(l=>l.QuantityOnHand):0.####} · 期初成本 {lines.Sum(l=>l.Amount):N2}"));
        if(finance?.Summary is {} summary)
        {
            Editor.Children.Add(Heading("财务期初记录"));
            Editor.Children.Add(Text($"资金 {summary.Funds:N2} · 应收 {summary.Receivables:N2} · 应付 {summary.Payables:N2}\n预付 {summary.AdvancesPaid:N2} · 预收 {summary.AdvancesReceived:N2}\n其他资产 {summary.OtherAssets:N2} · 其他负债 {summary.OtherLiabilities:N2}\n净资产 {summary.ExpectedEquity:N2} · 差额 {summary.Difference:N2}"));
            foreach(var fund in finance.Detail.Funds)Editor.Children.Add(Text($"资金账户 {fund.Name} · 期初余额 {fund.Amount:N2}"));
            foreach(var item in finance.Detail.Balances.Concat(finance.Detail.OtherItems))
            {
                var auxiliary=ShopOpeningAuxiliaries.Find(item.AuxiliaryCode);
                Editor.Children.Add(Text($"{item.Kind} · {item.Party} · 原单据 {item.Reference}\n{auxiliary?.Code} {auxiliary?.Name}\n金额 {item.Amount:N2} · 日期 {item.DueDate:yyyy-MM-dd} · {item.Note}"));
                foreach(var photo in item.Photos??[])Editor.Children.Add(Action("查看原单据照片",$"OpeningRecordPhoto{photo.Id:N}",ct=>OpeningPhotoViewer.ShowAsync(PageSurface,photo,ct)));
            }
            Editor.Children.Add(Text("历史欠款与费用保留为会计期初辅助明细，不生成虚构销售／采购单，也不再次记为当期收入或支出。"));
            Editor.Children.Add(Action("导出财务期初明细","OpeningFinancialExport",async token=>
            {
                using var stream=new MemoryStream(JsonSerializer.SerializeToUtf8Bytes(finance,ShopOperationsJsonContext.Default.ShopOpeningFinancialRecord),false);
                var saved=await FileSaver.Default.SaveAsync($"财务期初-{CurrentOperationsShop.Id}.json",stream,token);
                Message(saved.IsSuccessful?"财务期初明细已导出。":"未导出，可重试。");
            }));
        }
        Editor.Children.Add(Action("导出期初记录","OpeningRecordsExport",async token=>
        {
            using var stream=new MemoryStream(JsonSerializer.SerializeToUtf8Bytes(lines,ShopOperationsJsonContext.Default.ShopOpeningLineArray),false);
            var saved=await FileSaver.Default.SaveAsync($"期初记录-{CurrentOperationsShop.Id}.json",stream,token);
            Message(saved.IsSuccessful?"期初记录已导出。":"未导出，可重试。");
        }));
        Editor.Children.Add(Action("库存对账","OpeningRecordsReconcile",async token=>
        {
            var result=await Get<ShopInventoryReconciliation>("/inventory/reconciliation",token);
            Message($"当前库存对账：差异 {result.MismatchCount} 项；历史期初记录未改变。");
        }));
        foreach(var line in lines)
            Rows.Children.Add(Text($"{line.Name}\n实存 {line.QuantityOnHand:0.####} · 预留 {line.QuantityReserved:0.####} · 单位成本 {line.UnitCost:0.####} · 成本金额 {line.Amount:N2}"));
    }
}
