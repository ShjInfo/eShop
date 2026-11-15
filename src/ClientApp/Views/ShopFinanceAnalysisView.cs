using eShop.ClientApp.Services.Shops;
using eShop.ClientApp.Services.Help;
using eShop.Shop.API;

namespace eShop.ClientApp.Views;

public sealed class ShopFinanceAnalysisView : ShopFinancePage
{
    private readonly Picker _kind = new() { ItemsSource = new[] { "订单毛利", "商品毛利", "客户贡献" }, SelectedIndex = 0, AutomationId = "FinanceAnalysisKind" };
    private readonly Picker _warehouse = new() { AutomationId = "FinanceAnalysisWarehouse" };
    private readonly Picker _channel = new() { ItemsSource = new[] { "全部渠道", "门店零售", "平台订单" }, SelectedIndex = 0, AutomationId = "FinanceAnalysisChannel" };
    private readonly Entry _status = new() { Keyboard = Keyboard.Numeric, AutomationId = "FinanceAnalysisOrderStatus" };
    private readonly Entry _from = new() { Placeholder = "yyyy-MM-dd", AutomationId = "FinanceAnalysisFrom" };
    private readonly Entry _to = new() { Placeholder = "yyyy-MM-dd", AutomationId = "FinanceAnalysisTo" };
    private readonly View _warehouseField;
    private readonly View _statusField;
    private bool _warehousesLoaded;

    public ShopFinanceAnalysisView(ShopRegistrationService service, IShopService direct)
        : base(service, direct, "shop-finance-analysis", "经营分析")
    {
        _warehouse.ItemDisplayBinding = new Binding(nameof(ShopWarehouseDto.Name));
        Filters.Children.Add(Text("期间毛利按发货或退货发生日归期。订单详情显示累计毛利。成本待核实时留空。"));
        Filters.Children.Add(Field("报表", _kind));
        Filters.Children.Add(Field("渠道", _channel));
        Filters.Children.Add(Pair(Field("开始日期（UTC）", _from), Field("结束日期（不含，UTC）", _to)));
        Filters.Children.Add(_statusField = Field("订单状态编号（可选）", _status));
        Filters.Children.Add(_warehouseField = Field("仓库（仅商品毛利）", _warehouse));
        _kind.SelectedIndexChanged += (_, _) => UpdateFilters();
        UpdateFilters();
    }

    protected override void ResetShop()
    {
        _from.Text = _to.Text = _status.Text = "";
        _warehouse.ItemsSource = null;
        _warehousesLoaded = false;
        _kind.SelectedIndex = 0;
        _channel.SelectedIndex = 0;
        Filters.IsVisible = false;
        UpdateFilters();
    }

    private void UpdateFilters()
    {
        _statusField.IsVisible = _kind.SelectedIndex == 0;
        _warehouseField.IsVisible = _kind.SelectedIndex == 1;
    }

    protected override async Task LoadPageAsync(int page, CancellationToken ct)
    {
        Filters.IsVisible = FeatureVersion >= 12 && HasInventory && Role is ("Owner" or "Accountant" or "Viewer");
        if (!Filters.IsVisible)
        {
            Message(!HasInventory || FeatureVersion < 12 ? "该店铺尚未启用毛利报表或未完成库存交割。" : "当前角色无权查看毛利报表。");
            return;
        }
        if (!_warehousesLoaded)
        {
            var warehouses = await Get<ShopWarehouseDto[]>("/inventory/warehouses", ct);
            ct.ThrowIfCancellationRequested();
            _warehouse.ItemsSource = new[] { new ShopWarehouseDto(0, "", "全部仓库", false, false) }.Concat(warehouses).ToArray();
            _warehouse.SelectedIndex = 0;
            _warehousesLoaded = true;
        }
        var query = Paging(page) + Param("from", _from.Text) + Param("to", _to.Text)
            + Param("channel", _channel.SelectedIndex switch { 1 => "InStore", 2 => "Platform", _ => null });
        SetHelpSection("gross-profit");
        AddHelp(Editor, HelpKeys.GrossProfit);
        switch (_kind.SelectedIndex)
        {
            case 1:
                var warehouse = (_warehouse.SelectedItem as ShopWarehouseDto)?.Id;
                var products = await Get<ShopGrossProfitPage<ShopGrossProfitProduct>>("/reports/gross-profit/products" + query
                    + Param("warehouseId", warehouse > 0 ? Number(warehouse) : null), ct);
                ct.ThrowIfCancellationRequested();
                Rows.Children.Add(Heading("商品毛利 · 按期间"));
                foreach (var row in products.Items)
                    Rows.Children.Add(Text($"{row.ProductName}{(row.IsBundle ? " · 套餐" : "")} · 净数量 {row.NetQuantity:0.####}\n"
                        + Metrics(row.NetRevenue, row.NetCost, row.GrossProfit, row.MissingCostEvents)));
                PageResult(page, products.Total);
                break;
            case 2:
                var customers = await Get<ShopGrossProfitPage<ShopGrossProfitCustomer>>("/reports/gross-profit/customers" + query, ct);
                ct.ThrowIfCancellationRequested();
                Rows.Children.Add(Heading("客户贡献 · 按期间"));
                foreach (var row in customers.Items)
                    Rows.Children.Add(Text($"{(row.CustomerId.HasValue ? $"客户 #{row.CustomerId}" : "未归属客户")} · 净数量 {row.NetQuantity:0.####}\n"
                        + Metrics(row.NetRevenue, row.NetCost, row.GrossProfit, row.MissingCostEvents)));
                PageResult(page, customers.Total);
                break;
            default:
                var orders = await Get<ShopGrossProfitPage<ShopGrossProfitOrder>>("/reports/gross-profit/orders" + query + Param("status", _status.Text), ct);
                ct.ThrowIfCancellationRequested();
                Rows.Children.Add(Heading("订单毛利 · 按期间"));
                foreach (var row in orders.Items)
                {
                    Rows.Children.Add(Text($"订单 {row.OrderNumber} · 状态 {row.OrderStatus} · 净数量 {row.NetQuantity:0.####}\n"
                        + Metrics(row.NetRevenue, row.NetCost, row.GrossProfit, row.MissingCostEvents)));
                    Rows.Children.Add(Action("查看订单毛利明细", $"FinanceAnalysisOrder{row.OrderId}", token => LoadDetailAsync(row.OrderId, token)));
                }
                PageResult(page, orders.Total);
                break;
        }
    }

    private async Task LoadDetailAsync(long id, CancellationToken ct)
    {
        var data = await Get<ShopGrossProfitDetail>($"/reports/gross-profit/order/{id}", ct);
        ct.ThrowIfCancellationRequested();
        Detail.Children.Clear();
        Detail.Children.Add(Heading($"订单 {data.Order.OrderNumber} · 累计毛利"));
        Detail.Children.Add(Text(Metrics(data.Order.NetRevenue, data.Order.NetCost, data.Order.GrossProfit, data.Order.MissingCostEvents),
            "FinanceAnalysisOrderTotals"));
        foreach (var line in data.Lines)
        {
            Detail.Children.Add(Text($"{line.ProductName} · " + (data.Events.Any(row => row.OrderItemId == line.OrderItemId)
                ? Metrics(line.NetRevenue, line.NetCost, line.GrossProfit, line.MissingCostEvents) : "未发货")));
        }
        foreach (var row in data.Events)
        {
            Detail.Children.Add(Text($"{(row.EventKind == "Delivery" ? "发货" : "退货")} {row.EventNumber} · {row.OccurredOnUtc:yyyy-MM-dd} UTC · 数量 {row.Quantity:0.####} · 原发货行 {row.OriginDeliveryItemId}\n"
                + Metrics(row.Revenue, row.Cost, row.GrossProfit, row.Cost.HasValue ? 0 : 1)));
            foreach (var component in data.Components.Where(component => component.EventKind == row.EventKind && component.EventItemId == row.EventItemId))
                Detail.Children.Add(Text($"组件 {component.ProductId} · 原出库组件行 {component.OriginDeliveryLineId} · 单位成本 {Money(component.UnitCost)} · 成本金额 {Money(component.CostAmount)}"));
        }
        await ShowDetailAsync(ct);
    }

    private static string Metrics(decimal revenue, decimal? cost, decimal? profit, long missing) =>
        $"净收入 {Money(revenue)} · 净成本 {MoneyOrMissing(cost)} · 毛利 {MoneyOrMissing(profit)}" +
        (missing > 0 ? $" · {missing} 条成本待核实" : "");
}
