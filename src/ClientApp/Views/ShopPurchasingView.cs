using System.Globalization;
using System.Net;
using CommunityToolkit.Maui.Storage;
using eShop.ClientApp.Services.Help;
using eShop.ClientApp.Services.Shops;
using eShop.ClientApp.Services.Theme;
using eShop.ClientApp.ViewModels;
using eShop.ClientApp.Views.Help;
using eShop.Shop.API;

namespace eShop.ClientApp.Views;

public sealed partial class ShopPurchasingView : ContentPageBase, IQueryAttributable
{
    private const int PageSize = 20;
    private readonly ShopRegistrationService _service;
    private readonly IShopService _direct;
    private readonly Picker _shops = new() { IsVisible = false };
    private readonly Label _shopName = new() { FontAttributes = FontAttributes.Bold, AutomationId = "PurchasingShopName" };
    private readonly Picker _kind = new() { Title = "选择报表或库存单据" };
    private readonly Picker _warehouse = new() { Title = "全部仓库" };
    private readonly Entry _search = new() { Placeholder = "供应商或单号" };
    private readonly Entry _product = new() { Placeholder = "商品编号（可选）", Keyboard = Keyboard.Numeric };
    private readonly Entry _from = new() { Placeholder = "开始日期 yyyy-MM-dd" };
    private readonly Entry _to = new() { Placeholder = "结束日期（不含）/库龄截至日" };
    private readonly Entry _filter = new() { Placeholder = "来源类型或库龄分档（可选）" };
    private readonly Entry _expiryDays = new() { Placeholder = "临期范围（天，默认 30）", Keyboard = Keyboard.Numeric };
    private readonly Picker _purchaseStatus = new() { Title = "采购状态" };
    private readonly ScrollView _scroll;
    private readonly Grid _purchasingSurface;
    private readonly Label _notice = new() { FontAttributes = FontAttributes.Bold };
    private readonly Label _message = new() { AutomationId = "PurchasingMessage" };
    private readonly Label _pageLabel = new();
    private readonly VerticalStackLayout _rows = new() { Spacing = 6 };
    private readonly VerticalStackLayout _detail = new() { Spacing = 7 };
    private readonly VerticalStackLayout _editor = new() { Spacing = 7 };
    private readonly VerticalStackLayout _tools = new() { Spacing = 7 };
    private readonly Dictionary<string, Guid> _postKeys = [];
    private readonly Button _previous;
    private readonly Button _next;
    private readonly Button _create;
    private CancellationTokenSource _scope = new();
    private ShopCapabilitiesDto _capabilities;
    private ShopWarehouseDto[] _warehouses = [];
    private ShopOperationsTarget _shop;
    private AdminNavigationHost _navigation;
    private (string Section, int? Shop, bool Direct) _route = ("shop-purchases", null, false);
    private bool _visible;
    private bool _loadingShops;
    private bool _busy;
    private int _page;
    private bool _hasMore;
    private bool _pageLoaded;
    private readonly string[] _kinds = ["收发存", "库存变动", "低库存", "库龄", "盘点", "调拨"];
    private bool _updatingKinds;

    public ShopPurchasingView(ShopRegistrationService service, IShopService direct)
    {
        _service = service;
        _direct = direct;
        _shops.AutomationId = "PurchasingShop";
        _shops.ItemDisplayBinding = new Binding(nameof(ShopOperationsTarget.DisplayName));
        _shops.SelectedIndexChanged += (_, _) =>
        {
            if (!_loadingShops && _visible)
                SelectShop(_shops.SelectedItem as ShopOperationsTarget);
        };
        _warehouse.ItemDisplayBinding = new Binding(nameof(ShopWarehouseDto.Name));
        _kind.ItemsSource = _kinds;
        _purchaseStatus.ItemsSource = new[] { "全部状态", "草稿", "已提交", "已审核", "部分收货", "已收货", "已关闭", "已取消" };
        _purchaseStatus.SelectedIndex = 0;
        _kind.SelectedIndex = 0;
        _kind.SelectedIndexChanged += (_, _) => { if (_visible && IsReports && !_updatingKinds) Refresh(); };
        _previous = Action("上一页", ct => LoadPageAsync(_page - 1, ct));
        _next = Action("下一页", ct => LoadPageAsync(_page + 1, ct));
        _create = Action("新建采购单", CreateCurrentAsync);
        var refresh = Action("查询 / 刷新", async ct => { await CapabilitiesAsync(ct); await LoadPageAsync(0, ct); });
        _tools.Children.Add(_kind);
        _tools.Children.Add(_warehouse);
        _tools.Children.Add(_search);
        _tools.Children.Add(_purchaseStatus);
        _tools.Children.Add(_product);
        _tools.Children.Add(_from);
        _tools.Children.Add(_to);
        _tools.Children.Add(_filter);
        _tools.Children.Add(_expiryDays);
        _tools.Children.Add(new HorizontalStackLayout { Spacing = 8, Children = { refresh, _create } });

        var stack = new VerticalStackLayout
        {
            Padding = 16, Spacing = 10, Children =
            {
                _shopName, _shops, _notice, _helpHeader, _message, _errorHelp, _tools, _writeHelp, _rows,
                new HorizontalStackLayout { Spacing = 8, Children = { _previous, _pageLabel, _next } },
                _detail, _editor
            }
        };
        _scroll = new ScrollView { Content = stack };
        _helpSheet = new HelpSheet(_purchasingHelp);
        _purchasingSurface = new Grid { Children = { _scroll, _helpSheet } };
        Content = _purchasingSurface;
        UpdateControls();
    }

    internal bool DirectShop => _shop?.Direct ?? _route.Direct;
    internal int? ShopId => _shop?.Id ?? _route.Shop;
    private bool IsReports => _route.Section == "shop-inventory-reports";
    private bool IsPayables => _route.Section == "shop-payables";
    private string Role => _capabilities?.Role;
    private bool CanPurchase => ShopPurchasingAccess.CanPurchase(Role);
    private bool CanStock => ShopPurchasingAccess.CanHandleStock(Role);
    private bool Owner => ShopPurchasingAccess.CanApprove(Role);
    private bool CanWrite => _capabilities is { } cap && ShopPurchasingAccess.WritesEnabled(cap.InventoryEnabled, cap.WriteMode);

    public void ApplyQueryAttributes(IDictionary<string, object> query)
    {
        var section = query.TryGetValue("section", out var value) && value?.ToString() is
            "shop-payables" or "shop-inventory-reports" or "shop-purchases" ? value.ToString() : "shop-purchases";
        var shop = query.TryGetValue("shopId", out var id) ? int.TryParse(id?.ToString(), out var parsed) && parsed>0 ? (int?)parsed : 0 : null;
        var direct = query.TryGetValue("direct", out var directValue) && bool.TryParse(directValue?.ToString(), out var enabled) && enabled;
        var next = (section, shop, direct);
        var changed = next != _route;
        _route = next;
        Title = section switch { "shop-payables" => "暂估应付", "shop-inventory-reports" => "库存报表", _ => "采购管理" };
        if (_navigation is null)
        {
            AdminNavigationHost.WrapChild(this, section);
            _navigation = (AdminNavigationHost)Content;
        }
        else
            _navigation.UpdateCurrentSection(section);
        if (changed && _visible)
            Reload();
    }

    protected override void OnAppearing()
    {
        base.OnAppearing();
        _visible = true;
        Reload();
    }

    protected override void OnDisappearing()
    {
        _visible = false;
        _helpSheet.Close();
        CloseInventoryPrint();
        _scope.Cancel();
        base.OnDisappearing();
    }

    private void Renew()
    {
        _scope.Cancel();
        _scope.Dispose();
        _scope = new();
        _busy = false;
    }

    private void Reload()
    {
        Renew();
        Reset(null);
        _loadingShops = true;
        _shops.ItemsSource = null;
        _loadingShops = false;
        var route = _route;
        _ = RunAsync(async ct =>
        {
            ShopOperationsTarget[] shops;
            ShopWorkspaceSelection selection;
            if (route.Direct)
            {
                var direct = await _direct.GetDirectShopAsync(ct);
                shops = [new(direct.GlobalShopId, direct.Name, true)];
                selection = ShopWorkspaceSelection.Resolve([new(direct.GlobalShopId,direct.Name,"","",false)],route.Shop);
            }
            else
            {
                var directory = await _service.GetOperationsDirectoryAsync(ct);
                selection = ShopWorkspaceSelection.Resolve(directory,route.Shop,
                    Handler?.MauiContext?.Services.GetService<IShopContext>()?.CurrentShopId,CurrencyDisplayState.Current.LastShopId);
                shops = directory.Select(shop => new ShopOperationsTarget(shop.Id, shop.Name, false)).ToArray();
            }
            ct.ThrowIfCancellationRequested();
            var chosen = shops.FirstOrDefault(shop => shop.Id == selection.Selected?.Id);
            _loadingShops = true;
            _shops.ItemsSource = shops;
            _shops.SelectedItem = chosen;
            _shops.IsVisible = false;
            _shopName.IsVisible = !_shops.IsVisible;
            _shopName.Text = chosen?.Name ?? "未进入经营店铺";
            _loadingShops = false;
            Reset(chosen);
            if (chosen is null)
                _message.Text = selection.Message;
            else
                await LoadShopAsync(ct);
        });
    }

    private void SelectShop(ShopOperationsTarget shop)
    {
        Renew();
        Reset(shop);
        if (shop is not null)
            _ = RunAsync(LoadShopAsync);
    }

    private void Reset(ShopOperationsTarget shop)
    {
        CloseInventoryPrint();
        _shop = shop;
        _capabilities = null;
        SetReportKinds(_kinds);
        _warehouses = [];
        _warehouse.ItemsSource = null;
        _search.Text = _product.Text = _from.Text = _to.Text = _filter.Text = "";
        _expiryDays.Text = "";
        _purchaseStatus.SelectedIndex = 0;
        _postKeys.Clear();
        ClearList();
        _notice.Text = _message.Text = "";
        UpdateControls();
    }

    private async Task LoadShopAsync(CancellationToken ct)
    {
        await CapabilitiesAsync(ct);
        if (_capabilities is not { FeatureVersion: >= 8 })
            return;
        var warehouses = await Get<ShopWarehouseDto[]>("/inventory/warehouses", ct);
        ct.ThrowIfCancellationRequested();
        _warehouses = warehouses;
        _warehouse.ItemsSource = new[] { new ShopWarehouseDto(0, "", "全部仓库", false, false) }.Concat(warehouses).ToArray();
        _warehouse.SelectedIndex = 0;
        await LoadPageAsync(0, ct);
    }

    private async Task CapabilitiesAsync(CancellationToken ct)
    {
        if (_shop is null)
            return;
        var cap = await Get<ShopCapabilitiesDto>("/capabilities", ct);
        ct.ThrowIfCancellationRequested();
        _capabilities = cap;
        var kinds = cap.FeatureVersion >= 21 && cap.Role is "Owner" or "Warehouse" or "Purchaser"
            ? _kinds.Append("临期").ToArray() : _kinds;
        SetReportKinds(kinds);
        _notice.Text = !cap.InventoryEnabled ? "请先完成开店设置并启用库存。当前仅可查看采购历史，不能新建或过账。"
            : cap.FeatureVersion < 8 ? "当前店铺尚未启用采购库存功能。"
            : cap.WriteMode != 0 ? $"维护模式 · {cap.Role} · 只读"
            : $"当前角色：{cap.Role}" + (CanPurchase || CanStock || Owner ? "" : " · 只读");
    }

    private void SetReportKinds(string[] kinds)
    {
        if (_kind.ItemsSource.Cast<string>().SequenceEqual(kinds))
            return;
        var selected = _kind.SelectedIndex;
        _updatingKinds = true;
        _kind.ItemsSource = kinds;
        _kind.SelectedIndex = selected >= 0 && selected < kinds.Length ? selected : 0;
        _updatingKinds = false;
    }

    private void Refresh()
    {
        Renew();
        ClearList();
        _ = RunAsync(ct => LoadPageAsync(0, ct));
    }

    private void ClearList()
    {
        SetPurchasingHelp();
        _rows.Children.Clear();
        _detail.Children.Clear();
        _editor.Children.Clear();
        _page = 0;
        _hasMore = false;
        _pageLoaded = false;
    }

    private async Task LoadPageAsync(int page, CancellationToken ct)
    {
        if (_shop is null || _capabilities is not { FeatureVersion: >= 8 } || page < 0)
            return;
        SetPurchasingHelp();
        _rows.Children.Clear();
        _detail.Children.Clear();
        _editor.Children.Clear();
        _pageLoaded = false;
        var warehouse = _warehouse.SelectedItem is ShopWarehouseDto { Id: > 0 } selected ? (long?)selected.Id : null;
        var product = OptionalNumber(_product.Text);
        var paging = $"?pageIndex={page}&pageSize={PageSize}";
        var search = Parameter("search", _search.Text);
        var warehouseFilter = Parameter("warehouseId", warehouse?.ToString(CultureInfo.InvariantCulture));
        var filters = paging + warehouseFilter + Parameter("productId", product?.ToString(CultureInfo.InvariantCulture));
        if (IsPayables)
        {
            await ShowPageAsync<ShopPayableRow>("/payables" + paging + search, row =>
                $"{row.SupplierName} · {row.DocumentNumber} / {row.PurchaseOrderNumber}\n{(row.SourceType == "PurchaseReturn" ? "退货冲减" : "收货应付")} {row.Amount:N2} {row.CurrencyCode} · 到期 {row.DueDate} · {PayableStatus(row)} · 已结 {row.SettledAmount:N2}", ct,
                row => token => row.SourceType == "PurchaseReturn" ? ShowReturnAsync(row.DocumentId, token) : ShowReceiptAsync(row.DocumentId, token));
        }
        else if (!IsReports)
        {
            var status = _purchaseStatus.SelectedIndex > 0 ? $"&status={_purchaseStatus.SelectedIndex - 1}" : "";
            var data = await Get<ShopPurchaseOrderPage>("/purchases" + paging + search + warehouseFilter + status, ct);
            ct.ThrowIfCancellationRequested();
            _hasMore = ((long)page + 1) * PageSize < data.Count;
            foreach (var row in data.Data)
                _rows.Children.Add(Action($"{row.OrderNumber} · {row.SupplierName} · {row.StatusLabel} · {row.TotalAmount:N2} CNY",
                    token => ShowPurchaseAsync(row.Id, token)));
        }
        else
        {
            var from = Parameter("from", _from.Text);
            var to = Parameter("to", _to.Text);
            switch (_kind.SelectedIndex)
            {
                case 0:
                    await ShowPageAsync<ShopStockSummaryRow>("/reports/inventory/stock-summary" + filters + from + to,
                        x => $"{x.ProductName} · {x.WarehouseName}\n数量 {x.OpeningQuantity:0.####} + {x.InQuantity:0.####} − {x.OutQuantity:0.####} = {x.ClosingQuantity:0.####} · 金额 {x.OpeningAmount:N2} + {x.InAmount:N2} − {x.OutAmount:N2} = {x.ClosingAmount:N2}", ct);
                    break;
                case 1:
                    await ShowPageAsync<ShopStockMovementRow>("/reports/inventory/movement" + filters + from + to + Parameter("sourceType", _filter.Text),
                        x => $"{x.ProductName} · {x.WarehouseName} · {x.SourceType}\n入 {x.InQuantity:0.####} / {x.InAmount:N2} · 出 {x.OutQuantity:0.####} / {x.OutAmount:N2} · {x.Entries} 笔", ct);
                    break;
                case 2:
                    await ShowPageAsync<ShopLowStockRow>("/reports/inventory/low-stock" + filters,
                        x => $"{x.ProductName} · {x.WarehouseName} · 可用 {x.QuantityAvailable:0.####} < 补货点 {x.ReorderPoint:0.####}", ct);
                    break;
                case 3:
                    await ShowPageAsync<ShopStockAgeRow>("/reports/inventory/age" + filters + Parameter("asOf", _to.Text) + Parameter("ageBucket", _filter.Text),
                        x => $"{x.ProductName} · {x.WarehouseName} · {x.AgeBucket} 天 · 批次 {x.BatchNo ?? "—"} · 剩余 {x.RemainingQuantity:0.####}", ct);
                    break;
                case 6:
                    var expiryFilters = filters + Parameter("days", _expiryDays.Text);
                    await ShowPageAsync<ShopExpiryRow>("/inventory/expiry" + expiryFilters,
                        x => $"{x.ProductName} · {x.WarehouseName} · 批次 {x.BatchNo ?? "—"}\n到期 {x.ExpiryDate} · 剩余 {x.RemainingQuantity:0.####} · {x.DaysToExpiry} 天 · " +
                            (x.Level == "Expired" ? "已过期" : x.Level == "Critical" ? "紧急" : "提醒"), ct);
                    _detail.Children.Add(new HorizontalStackLayout
                    {
                        Spacing = 8,
                        Children =
                        {
                            Action("导出 CSV", token => SaveExpiryAsync(expiryFilters, ShopReportFormat.All[0], token)),
                            Action("导出 XLSX", token => SaveExpiryAsync(expiryFilters, ShopReportFormat.All[1], token))
                        }
                    });
                    break;
                default:
                    var stocktake = _kind.SelectedIndex == 4;
                    await ShowPageAsync<ShopPurchasingDocument>((stocktake ? "/inventory/stocktakes" : "/inventory/transfers") + filters,
                        x => $"{(stocktake ? "盘点" : "调拨")} #{x.Number} · {DocumentStatus(x.Status)}", ct,
                        x => token => stocktake ? ShowStocktakeAsync(x.Id, token) : ShowTransferAsync(x.Id, token));
                    break;
            }
        }
        _page = page;
        _pageLoaded = true;
        if (_rows.Children.Count == 0)
            _rows.Children.Add(new Label { Text = "没有符合条件的记录。" });
    }

    private async Task SaveExpiryAsync(string filters, ShopReportFormat format, CancellationToken ct)
    {
        using var file = await _service.DownloadReportAsync(_shop,
            "/inventory/expiry/export" + filters + "&format=" + format.Extension, format, ct);
        ct.ThrowIfCancellationRequested();
        var saved = await FileSaver.Default.SaveAsync(file.FileName, file.Content, ct);
        ct.ThrowIfCancellationRequested();
        if (!saved.IsSuccessful && saved.Exception is not OperationCanceledException)
            throw new FormatException("无法保存临期报表，请检查保存位置。");
        _message.Text = saved.IsSuccessful ? "临期报表已保存。" : "已取消保存。";
    }

    private async Task ShowPageAsync<T>(string path, Func<T, string> text, CancellationToken ct,
        Func<T, Func<CancellationToken, Task>> action = null)
    {
        var result = await Get<ShopInventoryReportPage<T>>(path, ct);
        ct.ThrowIfCancellationRequested();
        _hasMore = result.HasMore;
        if (!string.IsNullOrWhiteSpace(result.Basis))
            _rows.Children.Add(new Label { Text = result.Basis });
        foreach (var row in result.Data)
        {
            if (action is null)
                _rows.Children.Add(new Label { Text = text(row) });
            else
                _rows.Children.Add(Action(text(row), action(row)));
        }
        if (result.Data.Count == 0 && _rows.Children.Count != 0)
            _rows.Children.Add(new Label { Text = "没有符合条件的记录。" });
    }

    private async Task ShowPurchaseAsync(long id, CancellationToken ct)
    {
        var order = await Get<ShopPurchaseOrder>($"/purchases/{id}", ct);
        ct.ThrowIfCancellationRequested();
        ShowDetail($"{order.OrderNumber} · {order.StatusLabel} · {order.SupplierName} · {order.WarehouseName}\n未税 {order.Subtotal:N2} · 税额 {order.TaxAmount:N2} · 含税 {order.TotalAmount:N2} CNY");
        AddInventoryPrint("purchase", id);
        SetPurchasingHelp(HelpKeys.Receiving, order.Status switch
        {
            0 or 1 => "采购单尚未审核。请等店主审核后再登记收货。",
            4 => "采购单已收齐。请打开收货记录核对已入库数量。",
            5 or 6 => "采购单已关闭或取消。请查原记录，仍需采购时联系采购人员。",
            _ => null
        });
        foreach (var line in order.Lines)
            _detail.Children.Add(new Label { Text = $"{line.ProductName} · 订 {line.Quantity:0.####} / 已收 {line.ReceivedQuantity:0.####} · 含税单价 {line.UnitPrice:N2} · 税 {line.TaxAmount:N2} · 行合计 {line.LineAmount:N2}" });
        if (CanPurchase && order.Status == 0)
        {
            AddWrite(_detail, "编辑草稿", token => EditPurchaseAsync(order, token));
            AddTransition(order, "submit", "提交审核");
        }
        if (Owner)
        {
            if (order.Status == 1) AddTransition(order, "approve", "审核采购单");
            if (order.Status is 0 or 1) AddTransition(order, "cancel", "取消采购单");
            if (order.Status is 2 or 3 or 4) AddTransition(order, "close", "关闭采购单");
        }
        if (CanStock && order.Status is 2 or 3)
            AddWrite(_detail, "新建收货单", token => OpenReceiptEditorAsync(order, token));
        await AddDocumentsAsync($"/purchases/{id}/receipts", "收货记录", ShowReceiptAsync, ct);
    }

    private async Task ShowReceiptAsync(long id, CancellationToken ct)
    {
        var doc = await Get<ShopGoodsReceipt>($"/purchase-receipts/{id}", ct);
        ct.ThrowIfCancellationRequested();
        ShowDetail($"收货 {doc.ReceiptNumber} · {DocumentStatus(doc.Status)} · 含税 {doc.TotalAmount:N2}");
        AddInventoryPrint("receipt", id);
        SetPurchasingHelp(HelpKeys.Receiving, doc.Status == 0
            ? "收货单尚未过账。退货前请由店主或仓管核对并过账收货。"
            : "收货单已过账。请核对入库与暂估应付，需退货时按原收货行办理。");
        foreach (var line in doc.Lines)
            _detail.Children.Add(new Label { Text = $"商品 #{line.ProductId} · 收货 {line.Quantity:0.####} · 成本 {line.UnitCost:0.####} · 批次 {line.BatchNo ?? "—"}" });
        AddPayable(doc.Payable);
        if (CanStock && doc.Status == 0)
            AddWrite(_detail, "过账收货", token => PostDocumentAsync<ShopGoodsReceipt>($"/purchase-receipts/{id}/post", () => ShowReceiptAsync(id, token), token));
        if (CanStock && doc.Status == 1)
            AddWrite(_detail, "按原收货行退货", _ => { OpenReturnEditor(doc); return Task.CompletedTask; });
        await AddDocumentsAsync($"/purchase-receipts/{id}/returns", "采购退货记录", ShowReturnAsync, ct);
        _detail.Children.Add(Action("返回采购单", token => ShowPurchaseAsync(doc.PurchaseOrderId, token)));
    }

    private async Task ShowReturnAsync(long id, CancellationToken ct)
    {
        var doc = await Get<ShopPurchaseReturn>($"/purchase-returns/{id}", ct);
        ct.ThrowIfCancellationRequested();
        ShowDetail($"采购退货 {doc.ReturnNumber} · {DocumentStatus(doc.Status)} · 含税 {doc.TotalAmount:N2}");
        AddInventoryPrint("return", id);
        SetPurchasingHelp(HelpKeys.PurchaseReturns, doc.Status == 1
            ? "退货单已过账。请核对库存出库和暂估应付冲减。" : null);
        foreach (var line in doc.Lines)
            _detail.Children.Add(new Label { Text = $"原收货行 #{line.GoodsReceiptLineId} · 商品 #{line.ProductId} · 退货 {line.Quantity:0.####} · 成本 {line.UnitCost:0.####}" });
        AddPayable(doc.Payable);
        if (CanStock && doc.Status == 0)
            AddWrite(_detail, "过账采购退货", token => PostDocumentAsync<ShopPurchaseReturn>($"/purchase-returns/{id}/post", () => ShowReturnAsync(id, token), token));
        _detail.Children.Add(Action("返回原收货单", token => ShowReceiptAsync(doc.GoodsReceiptId, token)));
    }

    private async Task ShowStocktakeAsync(long id, CancellationToken ct)
    {
        var doc = await Get<ShopStocktakeDocument>($"/inventory/stocktakes/{id}", ct);
        ct.ThrowIfCancellationRequested();
        ShowDetail($"盘点 #{id} · {DocumentStatus(doc.Status)} · {WarehouseName(doc.WarehouseId)}");
        AddInventoryPrint("stocktake", id);
        SetPurchasingHelp(HelpKeys.Stocktake, doc.Status == 1
            ? "盘点单已过账。请在库存变动中核对盘盈或盘亏。" : null);
        foreach (var line in doc.Lines)
            _detail.Children.Add(new Label { Text = $"商品 #{line.ProductId} · 账面 {line.ExpectedQuantity:0.####} · 实盘 {line.CountedQuantity:0.####} · 差异 {line.Difference:0.####}" });
        if (CanStock && doc.Status == 0)
            AddWrite(_detail, "过账盘点", token => PostDocumentAsync<ShopStocktakeDocument>($"/inventory/stocktakes/{id}/post", () => ShowStocktakeAsync(id, token), token));
    }

    private async Task ShowTransferAsync(long id, CancellationToken ct)
    {
        var doc = await Get<ShopStockTransferDocument>($"/inventory/transfers/{id}", ct);
        ct.ThrowIfCancellationRequested();
        ShowDetail($"调拨 #{id} · {DocumentStatus(doc.Status)} · {WarehouseName(doc.FromWarehouseId)} → {WarehouseName(doc.ToWarehouseId)}");
        AddInventoryPrint("transfer", id);
        SetPurchasingHelp(HelpKeys.Transfer, doc.Status == 1
            ? "调拨单已过账。请核对源仓出库和目标仓入库。" : null);
        foreach (var line in doc.Lines)
            _detail.Children.Add(new Label { Text = $"商品 #{line.ProductId} · 数量 {line.Quantity:0.####} · 金额 {line.Amount:N2}" });
        if (CanStock && doc.Status == 0)
            AddWrite(_detail, "过账调拨", token => PostDocumentAsync<ShopStockTransferDocument>($"/inventory/transfers/{id}/post", () => ShowTransferAsync(id, token), token));
    }

    private void ShowDetail(string heading)
    {
        _detail.Children.Clear();
        _editor.Children.Clear();
        _detail.Children.Add(_documentHelp);
        _detail.Children.Add(_detailWriteHelp);
        _detail.Children.Add(new Label { Text = heading, FontAttributes = FontAttributes.Bold });
        ScrollTo(_detail);
    }

    private async Task AddDocumentsAsync(string path, string title, Func<long, CancellationToken, Task> select, CancellationToken ct)
    {
        var list = new VerticalStackLayout { Spacing = 5 };
        _detail.Children.Add(list);
        await Load(0, ct);
        async Task Load(int page, CancellationToken token)
        {
            var result = await Get<ShopInventoryReportPage<ShopPurchasingDocument>>($"{path}?pageIndex={page}&pageSize={PageSize}", token);
            token.ThrowIfCancellationRequested();
            list.Children.Clear();
            list.Children.Add(new Label { Text = $"{title} · 第 {page + 1} 页" });
            foreach (var item in result.Data)
                list.Children.Add(Action($"{item.Number} · {DocumentStatus(item.Status)}", t => select(item.Id, t)));
            if (page > 0) list.Children.Add(Action("上一页记录", t => Load(page - 1, t)));
            if (result.HasMore) list.Children.Add(Action("下一页记录", t => Load(page + 1, t)));
        }
    }

    private void AddTransition(ShopPurchaseOrder order, string operation, string label)
    {
        AddWrite(_detail, label, async ct =>
        {
            if (operation is "approve" or "cancel" or "close" &&
                !await DisplayAlertAsync("确认采购操作", $"{label} {order.OrderNumber}？", "确认", "返回"))
                return;
            ct.ThrowIfCancellationRequested();
            var path = $"/purchases/{order.Id}/{operation}";
            var attempt = $"{path}:{order.RowVersion}";
            await Post<ShopPurchaseOrderTransitionRequest, ShopPurchaseOrder>(path, new(order.RowVersion), PostKey(attempt), ct);
            ct.ThrowIfCancellationRequested();
            await LoadPageAsync(_page, ct);
            await ShowPurchaseAsync(order.Id, ct);
            _postKeys.Remove(attempt);
            _message.Text = $"{label}成功。";
        });
    }

    private async Task PostDocumentAsync<T>(string path, Func<Task> refresh, CancellationToken ct)
    {
        await Post<ShopPurchaseOrderTransitionRequest, T>(path, null, PostKey(path), ct);
        ct.ThrowIfCancellationRequested();
        await LoadPageAsync(_page, ct);
        await refresh();
        _postKeys.Remove(path);
        _message.Text = "过账成功。";
    }

    private Task CreateCurrentAsync(CancellationToken ct) => IsReports ? EditStockAsync(_kind.SelectedIndex == 4, ct) : EditPurchaseAsync(null, ct);

    private Task<T> Get<T>(string path, CancellationToken ct) => _service.GetOperationAsync<T>(
        _shop ?? throw new InvalidOperationException("请选择店铺。"), path, ct);
    private Task<TResult> Post<T, TResult>(string path, T input, string key, CancellationToken ct) => _service.PostOperationAsync<T, TResult>(
        _shop ?? throw new InvalidOperationException("请选择店铺。"), path, input, key, ct);

    private string PostKey(string action)
    {
        if (!_postKeys.TryGetValue(action, out var key))
            _postKeys[action] = key = Guid.NewGuid();
        return key.ToString("D");
    }

    private Button Action(string caption, Func<CancellationToken, Task> callback)
    {
        var button = new Button { Text = caption };
        button.Clicked += async (_, _) => await RunAsync(callback);
        return button;
    }

    private void AddWrite(Layout layout, string text, Func<CancellationToken, Task> callback)
    {
        var button = Action(text, ct => CanWrite ? callback(ct) : Task.CompletedTask);
        button.ClassId = "PurchasingWrite";
        button.IsEnabled = CanWrite;
        layout.Children.Add(button);
    }

    private async Task RunAsync(Func<CancellationToken, Task> work)
    {
        if (_busy || _scope.IsCancellationRequested)
            return;
        var ct = _scope.Token;
        _busy = true;
        _message.Text = "";
        _errorHelp.Children.Clear();
        UpdateControls();
        try
        {
            await work(ct);
        }
        catch (Exception) when (ct.IsCancellationRequested) { }
        catch (Exception error) when (!ct.IsCancellationRequested)
        {
            if (error is ShopOperationsRequestException { Status: HttpStatusCode.Locked } && _capabilities is { } cap)
            {
                _capabilities = cap with { WriteMode = 2 };
                _notice.Text = $"维护模式 · {cap.Role} · 只读";
            }
            _message.Text = error switch
            {
                ShopOperationsRequestException { Status: HttpStatusCode.Conflict } => $"业务冲突（409）：{error.Message}",
                ShopOperationsRequestException { Status: HttpStatusCode.Locked } => $"只读（423）：{error.Message}",
                ShopOperationsRequestException { Status: HttpStatusCode.ServiceUnavailable } => $"服务暂不可用（503）：{error.Message}",
                HttpRequestException => "暂时无法连接店铺服务，请重试。",
                OperationCanceledException => "请求超时，可用原内容重试。",
                _ => error.Message
            };
            ShowPurchasingFailureHelp(error);
        }
        finally
        {
            if (!ct.IsCancellationRequested)
            {
                _busy = false;
                UpdateControls();
            }
        }
    }

    private void UpdateControls()
    {
        _kind.IsVisible = IsReports;
        _warehouse.IsVisible = !IsPayables;
        _search.IsVisible = !IsReports;
        _purchaseStatus.IsVisible = !IsReports && !IsPayables;
        _product.IsVisible = IsReports;
        _from.IsVisible = IsReports && _kind.SelectedIndex is 0 or 1;
        _to.IsVisible = IsReports && _kind.SelectedIndex is 0 or 1 or 3;
        _filter.IsVisible = IsReports && _kind.SelectedIndex is 1 or 3;
        _expiryDays.IsVisible = IsReports && _kind.SelectedIndex == 6;
        _create.IsVisible = !IsPayables && (IsReports ? CanStock && _kind.SelectedIndex is 4 or 5 : CanPurchase);
        _create.Text = IsReports ? (_kind.SelectedIndex == 4 ? "新建盘点" : "新建调拨") : "新建采购单";
        _create.IsEnabled = CanWrite && !_busy;
        _previous.IsEnabled = !_busy && _pageLoaded && _page > 0;
        _next.IsEnabled = !_busy && _pageLoaded && _hasMore;
        _pageLabel.Text = _pageLoaded ? $"第 {_page + 1} 页" : "";
        _rows.IsEnabled = _detail.IsEnabled = _editor.IsEnabled = !_busy;
        foreach (var button in _detail.Children.Concat(_editor.Children).OfType<Button>().Where(x => x.ClassId == "PurchasingWrite"))
            button.IsEnabled = CanWrite && !_busy;
        UpdatePurchasingHelp();
    }

    private void ScrollTo(VisualElement element) => Dispatcher.Dispatch(async () =>
    {
        if (_visible && element.Parent is not null)
            await _scroll.ScrollToAsync(element, ScrollToPosition.Start, false);
    });

    private void AddPayable(ShopGoodsReceiptPayable payable)
    {
        if (payable is not null)
            _detail.Children.Add(new Label { Text = $"暂估应付 {payable.Amount:N2} {payable.CurrencyCode} · 到期 {payable.DueDate:yyyy-MM-dd}" });
    }

    private string WarehouseName(long id) => _warehouses.FirstOrDefault(x => x.Id == id)?.Name ?? $"仓库 #{id}";
    private static string DocumentStatus(int status) => status switch { 0 => "草稿", 1 => "已过账", _ => "已红冲" };
    private static string PayableStatus(ShopPayableRow row) => row.Status != 0 ? $"状态 {row.Status}"
        : row.SettledAmount == 0 ? "未结" : "部分已结";
    private static string Parameter(string name, string value) => string.IsNullOrWhiteSpace(value)
        ? "" : $"&{name}={Uri.EscapeDataString(value.Trim())}";
    private static long? OptionalNumber(string value) => string.IsNullOrWhiteSpace(value) ? null
        : long.TryParse(value, out var number) && number > 0 ? number : throw new InvalidOperationException("请输入有效的商品编号。");
}

