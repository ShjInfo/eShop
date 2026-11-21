using System.Globalization;
using System.Net;
using eShop.ClientApp.Services;
using eShop.ClientApp.Services.Shops;
using eShop.ClientApp.Services.Theme;
using eShop.ClientApp.ViewModels.Base;
using eShop.Shop.API;

namespace eShop.ClientApp.ViewModels;

public sealed record ShopOperationRow(string Text, object Value);
public sealed record ShopOperationFilter(string Label, int? Value);

public partial class ShopOperationsViewModel(ShopRegistrationService service, IShopService directShop,
    IDialogService dialogs, INavigationService navigation, IShopContext shopContext = null) : ViewModelBase(navigation)
{
    private const int PageSize = 20;
    private CancellationTokenSource _scope = new();
    private readonly Dictionary<string, (object Payload, string Key)> _attempts = [];
    private int _page;
    private long _total;
    private int? _requestedShop;
    private long? _requestedProduct;
    private bool _direct;
    private string _section = "shop-finance-inventory";
    private (string Section, int? Shop, long? Product, bool Direct)? _route;
    private bool _initialized;
    private string _inventoryList = "balances";
    private ShopCapabilitiesDto _capabilities;

    // Picker.ItemsSource 是非泛型 IList，x:Static 要求静态类型可赋值，故用 List<T> 而不是 IReadOnlyList<T>。
    public static List<ShopOperationFilter> OrderFilters { get; } =
        [new("全部订单", null), new("待处理", 1), new("已取消", 4), new("已完成", 6), new("退款状态 8", 8), new("退款状态 9", 9)];
    public static List<ShopOperationFilter> PaymentFilters { get; } =
        [new("全部付款状态", null), new("待付款", 0), new("状态 1", 1), new("状态 2", 2)];
    public static List<ShopOperationFilter> DeliveryFilters { get; } =
        [new("全部发货状态", null), new("未发货", 0), new("部分发货", 1), new("已发齐", 2)];

    [ObservableProperty] private IReadOnlyList<ShopOperationsTarget> _shops = [];
    [ObservableProperty] private ShopOperationsTarget _selectedShop;
    [ObservableProperty] private bool _showShopSelector;
    [ObservableProperty] private IReadOnlyList<ShopWarehouseDto> _warehouses = [];
    [ObservableProperty] private ShopWarehouseDto _warehouse;
    [ObservableProperty] private IReadOnlyList<ShopOperationRow> _rows = [];
    [ObservableProperty] private ShopOperationRow _selectedRow;
    [ObservableProperty] private ShopOperationFilter _orderFilter = OrderFilters[0];
    [ObservableProperty] private ShopOperationFilter _paymentFilter = PaymentFilters[0];
    [ObservableProperty] private ShopOperationFilter _deliveryFilter = DeliveryFilters[0];
    [ObservableProperty] private string _search = "";
    [ObservableProperty] private bool _lowStock;
    [ObservableProperty] private string _message = "";
    [ObservableProperty] private string _modeNotice = "";
    [ObservableProperty] private bool _working;
    [ObservableProperty] private string _productNumber = "";
    [ObservableProperty] private string _adjustQuantity = "";
    [ObservableProperty] private string _unitCost = "";
    [ObservableProperty] private string _remark = "";
    [ObservableProperty] private ShopSalesOrderDetail _detail;
    [ObservableProperty] private IReadOnlyList<ShopOperationRow> _saleLines = [];
    [ObservableProperty] private IReadOnlyList<ShopOperationRow> _deliveryLines = [];
    [ObservableProperty] private ShopOperationRow _saleLine;
    [ObservableProperty] private ShopOperationRow _deliveryLine;
    [ObservableProperty] private string _deliveryQuantity = "";
    [ObservableProperty] private string _returnQuantity = "";
    [ObservableProperty] private string _carrier = "";
    [ObservableProperty] private string _tracking = "";
    [ObservableProperty] private string _returnReason = "";

    public string Section => _section;
    public bool IsInventory => _section == "shop-finance-inventory";
    public bool ShowContinueOpening => IsInventory && _capabilities is {InventoryEnabled:false,Role:"Owner"};
    public bool ShowOpeningRecords => IsInventory && _capabilities is {InventoryEnabled:true};
    public bool IsOrders => _section == "shop-orders";
    public bool IsSales => !IsInventory;
    public bool HasDetail => Detail is not null;
    public bool ShowWrites => _capabilities is { InventoryEnabled: true, Role: "Owner" };
    public bool CanWrite => ShowWrites && _capabilities.WriteMode == 0 && !Working;
    public bool CanComplete => CanWrite && Detail?.Order is { DeliveryStatus: 2, OrderStatus: not (4 or 6 or 8 or 9) };
    public bool CanDeliver => CanWrite && Detail?.Order is { DeliveryStatus: not 2, OrderStatus: not (4 or 6 or 8 or 9) };
    public bool CanPrevious => !Working && _page > 0;
    public bool CanNext => !Working && ((long)_page + 1) * PageSize < _total;
    public string PageLabel => $"第 {_page + 1} 页 · {_total} 条";
    public string OrderHeading => Detail is { Order: var order }
        ? $"订单 {order.OrderNumber} · {order.PayableAmount:N2} {order.CurrencyCode} · {PaymentLabel(order.PaymentStatus)} · 发货状态 {order.DeliveryStatus}"
        : "";
    private IReadOnlyList<ShopOperationRow> FormatSaleLines() => Detail?.Items.Select(x => new ShopOperationRow(
        $"{x.ProductName} · {x.Quantity:0} {(x.IsBundle ? "套" : "件")} · 已发 {x.DeliveredQuantity:0} · 已退 {x.ReturnedQuantity:0} · 可发 {x.AvailableToDeliver:0}", x)).ToArray() ?? [];
    private IReadOnlyList<ShopOperationRow> FormatDeliveryLines() => Detail?.Deliveries.Select(x =>
    {
        var item = Detail.Items.FirstOrDefault(i => i.Id == x.ShopOrderItemId);
        return new ShopOperationRow($"{x.DeliveryNumber} · {item?.ProductName} · 已发 {x.Quantity:0} · 已退 {x.ReturnedQuantity:0} · 可退 {x.AvailableToReturn:0} {(item?.IsBundle == true ? "套" : "件")} · {x.Carrier} {x.TrackingNumber}", x);
    }).ToArray() ?? [];

    public override void ApplyQueryAttributes(IDictionary<string, object> query)
    {
        var next = (
            Section: query.TryGetValue("section", out var section) && section is string name
                && name is "shop-orders" or "shop-returns" or "shop-finance-inventory" ? name : _section,
            Shop: query.TryGetValue("shopId", out var shop) ? int.TryParse(shop?.ToString(), out var id) && id>0 ? (int?)id : 0 : null,
            Product: query.TryGetValue("productId", out var product) && long.TryParse(product?.ToString(), out var number) ? (long?)number : null,
            Direct: query.TryGetValue("direct", out var direct) && bool.TryParse(direct?.ToString(), out var enabled) && enabled);
        if (_route == next) return;
        _route = next;
        var reload = _initialized && !_scope.IsCancellationRequested;
        if (_initialized)
        {
            if (SelectedShop is null) _selection = SwitchAsync(null);
            else SelectedShop = null;
            Shops = [];
        }
        (_section, _requestedShop, _requestedProduct, _direct) = next;
        OnPropertyChanged(nameof(IsInventory));
        OnPropertyChanged(nameof(IsOrders));
        OnPropertyChanged(nameof(IsSales));
        if (reload) _ = InitializeAsync();
    }

    public override async Task InitializeAsync()
    {
        if (_scope.IsCancellationRequested)
        {
            RenewScope();
            Working = false;
        }
        _initialized = true;
        var scope = _scope.Token;
        ShopOperationsTarget target = null;
        await RunAsync(async ct =>
        {
            if (_direct)
            {
                var shop = await directShop.GetDirectShopAsync(ct);
                ct.ThrowIfCancellationRequested();
                if (shop.GlobalShopId <= 0) throw new InvalidOperationException("无法确认直连店铺。");
                Shops = [new(shop.GlobalShopId, shop.Name, true)];
            }
            else
            {
                var shops = await service.GetOperationsDirectoryAsync(ct);
                ct.ThrowIfCancellationRequested();
                Shops = shops.Select(x => new ShopOperationsTarget(x.Id, x.Name, false)).ToArray();
                var selection = ShopWorkspaceSelection.Resolve(shops,_requestedShop,shopContext?.CurrentShopId,CurrencyDisplayState.Current.LastShopId);
                target = Shops.FirstOrDefault(x=>x.Id==selection.Selected?.Id);
                ShowShopSelector = !selection.Locked && Shops.Count > 1;
                Message = selection.Message;
            }
            if (_direct) { target=Shops.FirstOrDefault(x=>!_requestedShop.HasValue||x.Id==_requestedShop); ShowShopSelector=false; }
        });
        if (target is not null && !scope.IsCancellationRequested)
        {
            if (Equals(SelectedShop, target)) await SwitchAsync(target);
            else
            {
                SelectedShop = target;
                await _selection;
            }
        }
    }

    private Task _selection = Task.CompletedTask;
    partial void OnSelectedShopChanged(ShopOperationsTarget value) => _selection = SwitchAsync(value);

    public void Stop() => _scope.Cancel();

    private void RenewScope()
    {
        _scope.Cancel();
        _scope.Dispose();
        _scope = new();
    }

    private Task SwitchAsync(ShopOperationsTarget target)
    {
        RenewScope();
        Working = false;
        _capabilities = null;
        ModeNotice = "";
        _inventoryList = "balances";
        _attempts.Clear();
        _page = 0;
        _total = 0;
        Rows = [];
        SelectedRow = null;
        Warehouse = null;
        Warehouses = [];
        Detail = null;
        SaleLines = DeliveryLines = [];
        SaleLine = DeliveryLine = null;
        Search = AdjustQuantity = UnitCost = Remark = Carrier = Tracking = DeliveryQuantity = ReturnQuantity = ReturnReason = "";
        ProductNumber = target?.Id == _requestedShop ? _requestedProduct?.ToString(CultureInfo.InvariantCulture) ?? "" : "";
        _requestedProduct = null;
        LowStock = false;
        OrderFilter = OrderFilters[0];
        PaymentFilter = PaymentFilters[0];
        DeliveryFilter = DeliveryFilters[0];
        NotifyControls();
        return target is null ? Task.CompletedTask : RunAsync(ct => ReloadAsync(target, ct));
    }

    [RelayCommand]
    private Task RefreshAsync() => RunAsync(ct => ReloadAsync(RequireShop(), ct));

    [RelayCommand]
    private async Task ContinueOpeningAsync()
    {
        if(!ShowContinueOpening||Working||SelectedShop is not {} shop)return;
        await NavigationService.NavigateToAsync("ShopInventoryOpening",new Dictionary<string,object>{{"shopId",shop.Id},{"direct",shop.Direct}});
    }

    [RelayCommand]
    private async Task OpeningRecordsAsync()
    {
        if(!ShowOpeningRecords||Working||SelectedShop is not {} shop)return;
        await NavigationService.NavigateToAsync("ShopOpeningRecords",new Dictionary<string,object>{{"shopId",shop.Id},{"direct",shop.Direct}});
    }

    private async Task ReloadAsync(ShopOperationsTarget shop, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        _capabilities = null;
        NotifyControls();
        var capabilities = await service.GetOperationAsync<ShopCapabilitiesDto>(shop, "/capabilities", ct);
        ct.ThrowIfCancellationRequested();
        _capabilities = capabilities;
        ModeNotice = !capabilities.InventoryEnabled ? "请先完成开店设置并启用库存。当前仅可查看历史记录。"
            : capabilities.WriteMode == 1 ? "店铺正在期初交割，业务操作只读。"
            : capabilities.WriteMode != 0 ? "店铺处于维护模式，业务操作只读。"
            : capabilities.Role == "Viewer" ? "当前账号具有只读权限。" : "";
        NotifyControls();
        if (!capabilities.InventoryEnabled && IsInventory)
        {
            Rows = [];
            Detail = null;
            SaleLines = DeliveryLines = [];
            _total = 0;
            NotifyControls();
            return;
        }
        if (IsInventory || ShowWrites)
        {
            var warehouses = await service.GetOperationAsync<ShopWarehouseDto[]>(shop, "/inventory/warehouses", ct);
            ct.ThrowIfCancellationRequested();
            var selected = Warehouse?.Id;
            Warehouses = warehouses.Where(w => w.IsActive).ToArray();
            Warehouse = Warehouses.FirstOrDefault(w => w.Id == selected);
            if (!IsInventory || !string.IsNullOrWhiteSpace(ProductNumber))
                Warehouse ??= Warehouses.FirstOrDefault(w => w.IsDefault) ?? Warehouses.FirstOrDefault();
        }
        await LoadListAsync(shop, ct);
        if (Detail is { } detail) await LoadDetailAsync(shop, detail.Order.Id, ct);
    }

    [RelayCommand] private Task FilterAsync() => RunAsync(async ct =>
    {
        _page = 0;
        await LoadListAsync(RequireShop(), ct);
    });
    [RelayCommand] private Task PreviousAsync() => MoveAsync(-1);
    [RelayCommand] private Task NextAsync() => MoveAsync(1);
    private Task MoveAsync(int delta) => RunAsync(async ct =>
    {
        if (_page + delta < 0 || delta > 0 && ((long)_page + 1) * PageSize >= _total) return;
        var previous = _page;
        _page += delta;
        try { await LoadListAsync(RequireShop(), ct); }
        catch { if (!ct.IsCancellationRequested) _page = previous; throw; }
    });

    [RelayCommand] private Task BalancesAsync() => InventoryListAsync("balances");
    [RelayCommand] private Task LedgerAsync() => InventoryListAsync("ledger");
    [RelayCommand] private Task ReservationsAsync() => InventoryListAsync("reservations");
    private Task InventoryListAsync(string list) => RunAsync(async ct =>
    {
        if (list == "ledger") ProductId();
        _inventoryList = list;
        _page = 0;
        await LoadListAsync(RequireShop(), ct);
    });

    private async Task LoadListAsync(ShopOperationsTarget shop, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        if (_capabilities is null || IsInventory && !_capabilities.InventoryEnabled) return;
        var paging = $"pageIndex={_page}&pageSize={PageSize}";
        var warehouse = Warehouse is { } w ? $"&warehouseId={w.Id}" : "";
        var search = Uri.EscapeDataString(Search?.Trim() ?? "");
        if (IsInventory && _inventoryList == "balances")
        {
            var page = await service.GetOperationAsync<ShopInventoryBalancePage>(shop,
                $"/inventory/balances?{paging}{warehouse}&search={search}&lowStock={LowStock.ToString().ToLowerInvariant()}", ct);
            SetRows(page.Count, page.Data.Select(x => new ShopOperationRow(
                $"{x.Name}（#{x.ProductId}） · {WarehouseName(x.WarehouseId)} · 在手 {x.QuantityOnHand:0.####} · 预留 {x.QuantityReserved:0.####} · 可售 {x.QuantityAvailable:0.####} · 均价 {x.AverageCost:0.####}", x)), ct);
        }
        else if (IsInventory && _inventoryList == "ledger")
        {
            var page = await service.GetOperationAsync<ShopInventoryLedgerPage>(shop,
                $"/inventory/ledger?{paging}{warehouse}&productId={ProductId()}", ct);
            SetRows(page.Count, page.Data.Select(x => new ShopOperationRow(
                $"{x.OccurredOnUtc.ToLocalTime():g} · {x.SourceType} · {x.Quantity:+0.####;-0.####} · 结余 {x.BalanceAfter:0.####} · 单位成本 {x.UnitCost:0.####} · 金额 {x.Amount:N2} · {x.Remark}", x)), ct);
        }
        else if (IsInventory)
        {
            var page = await service.GetOperationAsync<ShopInventoryReservationPage>(shop, $"/inventory/reservations?{paging}", ct);
            SetRows(page.Count, page.Data.Select(x => new ShopOperationRow(
                $"商品 #{x.ProductId} · 订单 #{x.ShopOrderId} · {WarehouseName(x.WarehouseId)} · 数量 {x.Quantity:0.####} · 状态 {x.Status}", x)), ct);
        }
        else if (IsOrders)
        {
            var filters = Filter("status", OrderFilter) + Filter("paymentStatus", PaymentFilter) + Filter("deliveryStatus", DeliveryFilter);
            var page = await service.GetOperationAsync<ShopSalesPage<ShopSalesOrder>>(shop, $"/orders?{paging}&search={search}{filters}", ct);
            SetRows(page.Count, page.Data.Select(x => new ShopOperationRow(
                $"{x.OrderNumber} · {x.PayableAmount:N2} {x.CurrencyCode} · 订单状态 {x.OrderStatus} · {PaymentLabel(x.PaymentStatus)} · 发货状态 {x.DeliveryStatus}", x)), ct);
        }
        else
        {
            var page = await service.GetOperationAsync<ShopSalesPage<ShopSalesReturn>>(shop, $"/returns?{paging}", ct);
            SetRows(page.Count, page.Data.Select(x => new ShopOperationRow(
                $"{x.ReturnNumber} · 原订单 #{x.ShopOrderId} · 数量 {x.Quantity:0} · {RefundLabel(x.RefundStatus)}", x)), ct);
        }
    }

    private static string Filter(string key, ShopOperationFilter choice) => choice?.Value is { } value ? $"&{key}={value}" : "";
    private static string RefundLabel(int status) => status switch
    {
        0 => "无退款",
        1 => "待退款",
        2 => "已退款",
        _ => $"退款状态 {status}"
    };

    private static string PaymentLabel(int status) => status == 0 ? "待付款" : $"付款状态 {status}";
    private string WarehouseName(long id) => Warehouses.FirstOrDefault(w => w.Id == id)?.Name ?? $"仓库 #{id}";

    private void SetRows(long total, IEnumerable<ShopOperationRow> rows, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        Rows = rows.ToArray();
        SelectedRow = null;
        _total = total;
        Message = Rows.Count == 0 ? "没有符合条件的记录。" : "";
        NotifyControls();
    }

    [RelayCommand]
    private Task OpenSelectedAsync() => RunAsync(async ct =>
    {
        switch (SelectedRow?.Value)
        {
            case ShopInventoryBalanceDto balance:
                ProductNumber = balance.ProductId.ToString(CultureInfo.InvariantCulture);
                Warehouse = Warehouses.FirstOrDefault(x => x.Id == balance.WarehouseId);
                Message = $"已选商品：{balance.Name}。可查看流水或填写调整。";
                break;
            case ShopSalesOrder order:
                await LoadDetailAsync(RequireShop(), order.Id, ct);
                break;
            case ShopSalesReturn returned:
                await LoadDetailAsync(RequireShop(), returned.ShopOrderId, ct);
                break;
            default:
                Message = "请先选择一条记录。";
                break;
        }
    });

    private async Task LoadDetailAsync(ShopOperationsTarget shop, long orderId, CancellationToken ct)
    {
        var detail = await service.GetOperationAsync<ShopSalesOrderDetail>(shop, $"/orders/{orderId}", ct);
        ct.ThrowIfCancellationRequested();
        if (Detail?.Order.Id != orderId)
        {
            DeliveryQuantity = ReturnQuantity = Carrier = Tracking = ReturnReason = "";
        }
        var saleId = (SaleLine?.Value as ShopSalesOrderItem)?.Id;
        var deliveryId = (DeliveryLine?.Value as ShopSalesDeliveryItem)?.Id;
        Detail = detail;
        SaleLines = FormatSaleLines();
        DeliveryLines = FormatDeliveryLines();
        SaleLine = SaleLines.FirstOrDefault(x => ((ShopSalesOrderItem)x.Value).Id == saleId);
        DeliveryLine = DeliveryLines.FirstOrDefault(x => ((ShopSalesDeliveryItem)x.Value).Id == deliveryId);
        NotifyControls();
    }

    [RelayCommand]
    private Task AdjustAsync() => WriteAsync(async (shop, ct) =>
    {
        var product = ProductId();
        var warehouse = Warehouse?.Id ?? throw new InvalidOperationException("请选择仓库。");
        var quantity = ParseInventoryNumber(AdjustQuantity);
        if (quantity == 0) throw new InvalidOperationException("调整数量不能为零。");
        decimal? cost = string.IsNullOrWhiteSpace(UnitCost) ? null : ParseInventoryNumber(UnitCost);
        if (cost < 0 || quantity > 0 && cost is null || quantity < 0 && cost is not null)
            throw new InvalidOperationException("增加库存时请填写非负单位成本，减少库存时请留空。");
        var remark = Remark?.Trim();
        var key = Key("adjust", (warehouse, product, quantity, cost, remark));
        if (!await ConfirmAsync($"确认将商品 #{product} 的库存调整 {quantity:0.####}？", ct)) return "";
        var result = await service.PostOperationAsync<ShopInventoryAdjustmentRequest, ShopInventoryAdjustmentResult>(
            shop, "/inventory/adjustments", new(warehouse, key, remark, [new(product, quantity, cost)]), key, ct);
        ct.ThrowIfCancellationRequested();
        _attempts.Remove("adjust");
        AdjustQuantity = UnitCost = Remark = "";
        return $"库存已调整。可售 {result.Balances.First().QuantityAvailable:0.####}。";
    });

    [RelayCommand]
    private Task DeliverAsync() => WriteAsync(async (shop, ct) =>
    {
        var order = Detail?.Order ?? throw new InvalidOperationException("请先打开订单。");
        var item = SaleLine?.Value as ShopSalesOrderItem ?? throw new InvalidOperationException("请选择发货商品行。");
        var quantity = ParseSalesQuantity(DeliveryQuantity, item.AvailableToDeliver);
        var warehouse = Warehouse?.Id ?? throw new InvalidOperationException("请选择发货仓库。");
        var carrier = Carrier?.Trim();
        var tracking = Tracking?.Trim();
        var key = Key("deliver", (order.Id, warehouse, item.Id, quantity, carrier, tracking));
        var prompt = order.PaymentStatus == 0 ? "订单尚未付款。确认仍要发货？"
            : $"当前{PaymentLabel(order.PaymentStatus)}。确认发货？";
        if (!await ConfirmAsync(prompt, ct)) return "";
        var result = await service.PostOperationAsync<ShopSalesDeliveryRequest, ShopSalesDeliveryResult>(
            shop, $"/orders/{order.Id}/deliveries", new(warehouse, carrier, tracking, [new(item.Id, quantity)]), key, ct);
        ct.ThrowIfCancellationRequested();
        _attempts.Remove("deliver");
        DeliveryQuantity = "";
        return $"发货已登记。单号 {result.DeliveryNumber}。";
    });

    [RelayCommand]
    private Task ReturnAsync() => WriteAsync(async (shop, ct) =>
    {
        var order = Detail?.Order ?? throw new InvalidOperationException("请先打开订单。");
        var line = DeliveryLine?.Value as ShopSalesDeliveryItem ?? throw new InvalidOperationException("请选择原发货行。");
        var quantity = ParseSalesQuantity(ReturnQuantity, line.AvailableToReturn);
        var reason = ReturnReason?.Trim();
        if (string.IsNullOrWhiteSpace(reason)) throw new InvalidOperationException("请填写退货原因。");
        var key = Key("return", (order.Id, line.Id, quantity, reason));
        if (!await ConfirmAsync($"确认从发货单 {line.DeliveryNumber} 登记退货？", ct)) return "";
        var result = await service.PostOperationAsync<ShopSalesReturnRequest, ShopSalesReturn>(
            shop, $"/orders/{order.Id}/returns", new([new(line.Id, quantity)], reason), key, ct);
        ct.ThrowIfCancellationRequested();
        _attempts.Remove("return");
        ReturnQuantity = ReturnReason = "";
        return $"退货已登记。单号 {result.ReturnNumber}，待退款。";
    });

    [RelayCommand]
    private Task CompleteAsync() => WriteAsync(async (shop, ct) =>
    {
        var order = Detail?.Order ?? throw new InvalidOperationException("请先打开订单。");
        if (order.DeliveryStatus != 2) throw new InvalidOperationException("订单发齐后才能完成。");
        var key = Key("complete", order.Id);
        if (!await ConfirmAsync($"确认完成订单 {order.OrderNumber}？", ct)) return "";
        await service.PostOperationAsync<object, ShopSalesCompletionResult>(shop, $"/orders/{order.Id}/complete", null, key, ct);
        ct.ThrowIfCancellationRequested();
        _attempts.Remove("complete");
        return "订单已完成。";
    });

    private Task WriteAsync(Func<ShopOperationsTarget, CancellationToken, Task<string>> action)
    {
        if (!CanWrite) return Task.CompletedTask;
        return RunAsync(async ct =>
        {
            var shop = RequireShop();
            string outcome;
            try { outcome = await action(shop, ct); }
            catch (ShopOperationsRequestException ex) when (ex.Status is HttpStatusCode.Conflict or HttpStatusCode.Locked)
            {
                try { await ReloadAsync(shop, ct); }
                catch (Exception) when (!ct.IsCancellationRequested) { Message = ex.Message + " 刷新失败，请手动刷新。"; return; }
                ct.ThrowIfCancellationRequested();
                Message = ex.Message;
                return;
            }
            if (string.IsNullOrEmpty(outcome)) return;
            try { await ReloadAsync(shop, ct); }
            catch (Exception) when (!ct.IsCancellationRequested) { outcome += " 刷新失败，请手动刷新。"; }
            ct.ThrowIfCancellationRequested();
            Message = outcome;
        });
    }

    private async Task<bool> ConfirmAsync(string message, CancellationToken ct)
    {
        var confirmed = await dialogs.ShowConfirmationAsync(message, "确认操作", "确认", "取消");
        ct.ThrowIfCancellationRequested();
        return confirmed;
    }

    private string Key(string action, object payload)
    {
        if (_attempts.TryGetValue(action, out var attempt) && Equals(attempt.Payload, payload))
            return attempt.Key;
        var key = Guid.NewGuid().ToString("N");
        _attempts[action] = (payload, key);
        return key;
    }

    private long ProductId() => long.TryParse(ProductNumber, out var id) && id > 0
        ? id : throw new InvalidOperationException("请选择库存商品或填写有效的商品编号。");

    private ShopOperationsTarget RequireShop() => SelectedShop ?? throw new InvalidOperationException("请选择店铺。");

    private static decimal ParseInventoryNumber(string value) =>
        decimal.TryParse(value, out var number) && number is > -100_000_000_000_000m and < 100_000_000_000_000m
            && number == decimal.Round(number, 4)
            ? number : throw new InvalidOperationException("请输入有效数字，最多四位小数。");

    private static int ParseSalesQuantity(string value, decimal available) =>
        int.TryParse(value, NumberStyles.None, CultureInfo.CurrentCulture, out var quantity)
            && quantity > 0 && quantity <= available
            ? quantity : throw new InvalidOperationException("请输入可操作范围内的正整数件数或套数。");

    private async Task RunAsync(Func<CancellationToken, Task> action)
    {
        if (Working || _scope.IsCancellationRequested) return;
        var ct = _scope.Token;
        Working = true;
        NotifyControls();
        Message = "";
        try { await action(ct); }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { }
        catch (OperationCanceledException) { if (!ct.IsCancellationRequested) Message = "请求超时。请用相同内容重试。"; }
        catch (Exception ex) { if (!ct.IsCancellationRequested) Message = ex.Message; }
        finally
        {
            if (!ct.IsCancellationRequested)
            {
                Working = false;
                NotifyControls();
            }
        }
    }

    private void NotifyControls()
    {
        foreach (var name in new[] { nameof(ShowWrites), nameof(CanWrite), nameof(CanComplete), nameof(CanDeliver),
            nameof(CanPrevious), nameof(CanNext), nameof(PageLabel), nameof(HasDetail), nameof(OrderHeading),nameof(ShowContinueOpening),nameof(ShowOpeningRecords) })
            OnPropertyChanged(name);
    }
}
