using eShop.ClientApp.Services.Shops;

namespace eShop.ClientApp.Views;

// Read-only platform service estimates, separate from business accounting and opening inputs.
public sealed class ShopServiceCostsView:ShopFinancePage
{
    private readonly ShopRegistrationService _costs;
    public ShopServiceCostsView(ShopRegistrationService service,IShopService direct)
        :base(service,direct,"shop-service-costs","后台费用",paginated:false){_costs=service;}
    protected override bool CompactWorkspace=>true;
    protected override void ResetShop() { }
    protected override async Task LoadPageAsync(int page,CancellationToken ct)
    {
        if(CurrentOperationsShop is not {} shop)return;
        if(shop.Direct){Editor.Children.Add(Text("自托管店铺的 AI 费用查询尚未接入。"));return;}
        if(Role is not ("Owner" or "Accountant")){Editor.Children.Add(Text("仅本店店主或会计可查看后台费用。"));return;}
        var summary=await _costs.GetOpeningAiUsageAsync(shop.Id,ct);ct.ThrowIfCancellationRequested();
        Editor.Children.Add(Heading("后台费用"));
        Editor.Children.Add(Text($"{CurrentOperationsShop.Name} · {summary.Month} · 仅本店"));
        var content=new VerticalStackLayout {Spacing=10};
        content.Children.Add(Heading("AI 指导"));
        content.Children.Add(Text($"本月预估 ¥{summary.EstimatedCost:0.000000} · 已扣费 ¥{summary.ShopCharge:0.00}","ShopAiCostSummary"));
        content.Children.Add(Text($"输入 {summary.InputTokens:N0}（含缓存 {summary.CachedInputTokens:N0}）· 输出 {summary.OutputTokens:N0} Token"));
        content.Children.Add(Text($"月度预算 ¥{summary.MonthlyBudget:0.00} · 待对账预算占用 ¥{summary.ReservedCost:0.000000}"));
        content.Children.Add(Text("标价预估尚未抵扣服务商优惠，不代表最终账单；当前不自动扣费。"));
        var details=new VerticalStackLayout {Spacing=12,IsVisible=false,AutomationId="ShopAiCostDetails"};
        foreach(var item in summary.Items)
            details.Children.Add(Text($"{item.CreatedAt.ToLocalTime():MM-dd HH:mm} · {item.Provider}／{item.Model} · {State(item.State)}\n输入 {item.InputTokens?.ToString("N0")??"待核实"}（含缓存 {item.CachedInputTokens?.ToString("N0")??"待核实"}）· 输出 {item.OutputTokens?.ToString("N0")??"待核实"}\n预估 ¥{item.EstimatedCost?.ToString("0.000000")??"待对账"} · 已扣费 ¥{item.ShopCharge:0.00}\n计价 {item.PriceVersion} · 规则 {item.RulesVersion}"));
        if(summary.Items.Length==0)details.Children.Add(Text("本月暂无 AI 指导记录。"));
        var toggle=new Button {Text="展开最近30条明细",AutomationId="ShopAiCostToggle"};
        toggle.Clicked+=(_,_)=>{details.IsVisible=!details.IsVisible;toggle.Text=details.IsVisible?"收起明细":"展开最近30条明细";};
        content.Children.Add(toggle);content.Children.Add(details);
        Editor.Children.Add(new Border {Content=content,Padding=16,Stroke=Colors.LightGray});
        Editor.Children.Add(Action("刷新费用","ShopAiCostRefresh",async token=>{Editor.Children.Clear();await LoadPageAsync(0,token);}));
    }
    private static string State(string value)=>value switch {"Completed"=>"已完成","InvalidResponse"=>"已使用规则帮助","Pending"=>"处理中","NeedsReconciliation"=>"待对账",_=>"待核实"};
}
