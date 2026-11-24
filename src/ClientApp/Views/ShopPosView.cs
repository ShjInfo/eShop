using System.ComponentModel;
using System.Globalization;
using eShop.ClientApp.Services.Pos;
using eShop.ClientApp.Services.Shops;
using eShop.Shop.API;
using ApiReceipt = eShop.Shop.API.PosReceipt;
using Receipt = eShop.ClientApp.Services.Pos.PosReceipt;

namespace eShop.ClientApp.Views;

public sealed partial class ShopPosView : ShopFinancePage
{
    private readonly Picker _terminal = new() { AutomationId = "PosTerminal" };
    private readonly Entry _pickupCode = Input("PosPickupCode");
    private readonly Entry _terminalName = Input("PosTerminalName");
    private readonly Entry _warehouse = Input("PosWarehouse", true);
    private readonly Entry _tax = Input("PosTax", true);
    private readonly Entry _reportShift = Input("PosReportShift", true);
    private readonly Entry _qrCount = Input("PosQrCount", true);
    private readonly Entry _qrNote = Input("PosQrNote");
    private readonly Entry _countedCash = Input("PosCountedCash", true);
    private readonly Entry _countedCard = Input("PosCountedCard", true);
    private readonly Entry _nextOpening = Input("PosNextOpening", true);
    private readonly Entry _nextReason = Input("PosNextOpeningReason");
    private readonly Entry _nextCashier = Input("PosNextCashier");
    private readonly Entry _cutover = Input("PosDayCut");
    private readonly DatePicker _businessDay = new() { AutomationId = "PosBusinessDay" };
    private readonly VerticalStackLayout _dayPanel = new() { Spacing = 4 };
    private bool _dayInitialized;
    private readonly Entry _cash = Input("PosCashCount", true);
    private readonly Entry _barcode = Input("PosBarcode");
    private readonly Entry _member = Input("PosMember");
    private readonly Entry _customerPhone = Input("PosCustomerPhone");
    private readonly Entry _coupon = Input("PosCoupon");
    private readonly Entry _discount = Input("PosDiscount", true);
    private readonly Entry _redeemPoints = Input("PosRedeemPoints", true);
    private readonly Entry _received = Input("PosReceived", true);
    private readonly Entry _receiptId = Input("PosReceiptId", true);
    private readonly Entry _returnQuantity = Input("PosReturnQuantity", true);
    private readonly Entry _printer = Input("PosPrinterName");
    private readonly Picker _paper = new() { ItemsSource = new[] { "80 mm", "58 mm" }, SelectedIndex = 0 };
    private readonly Picker _hardware = new() { ItemsSource = new[] { "模拟器", "Windows RAW" }, SelectedIndex = 0, AutomationId = "PosHardware" };
    private readonly Picker _method = new() { ItemsSource = new[] { "现金", "银行卡", "手工扫码" }, SelectedIndex = 0, AutomationId = "PosMethod" };
    private readonly Picker _provider = new() { ItemsSource = new[] { "Manual", "Sandbox" }, SelectedIndex = 0, AutomationId = "PosProvider" };
    private readonly Picker _returnLine = new() { AutomationId = "PosReturnLine" };
    private readonly VerticalStackLayout _matches = new() { Spacing = 4 };
    private readonly VerticalStackLayout _cartPanel = new() { Spacing = 4 };
    private readonly VerticalStackLayout _receiptPanel = new() { Spacing = 4 };
    private readonly VerticalStackLayout _summaryPanel = new() { Spacing = 4 };
    private readonly Label _shiftStatus = Text("", "PosShiftStatus");
    private readonly Label _scanStatus = Text("", "PosScanStatus");
    private readonly Label _memberStatus = Text("", "PosMemberStatus");
    private readonly Label _couponStatus = Text("", "PosCouponStatus");
    private readonly Label _total = Text("", "PosTotal");
    private readonly Dictionary<long, (PosProduct Product, int Quantity)> _cart = [];
    private readonly Dictionary<long, decimal> _overrides = new();
    private string[] _permissions = [];
    private bool CanRefund => _permissions.Contains("pos.refund", StringComparer.Ordinal);
    private bool CanOverride => _permissions.Contains("pos.price_override", StringComparer.Ordinal);
    private bool CanClose => _permissions.Contains("pos.close", StringComparer.Ordinal);
    private readonly Queue<string> _scans = new();
    private readonly Dictionary<string, PosProduct> _knownBarcodes = new(StringComparer.Ordinal);
    private readonly PosCashQueue _cashQueue = new(Path.Combine(FileSystem.AppDataDirectory, "PosCashQueue"));
    private PosSaleScope _saleScope;
    private readonly ShopRegistrationService _posService;
    private readonly Dictionary<string, (string Fingerprint, Guid Key)> _pending = [];
    private PosShift _shift;
    private long? _lastShift;
    private PosMember _selectedMember;
    private PosCouponInfo _selectedCoupon;
    private ApiReceipt _receipt;
    private IReceiptPrinter _printerDevice;
    private PosHardwareOptions _printerOptions;
    private bool _loadingTerminals;
    private BarcodeScannerView _cameraScanner;
    private Grid _electronicReceiptOverlay;

    private readonly IShopContext _customerShop;
    private readonly Services.Identity.CustomerContext _customerContext;
    private Services.Identity.CustomerContext.Scope _customerScope;
    private int? _catalogShop;
    private bool _closingCatalogPos;

    public ShopPosView(ShopRegistrationService service, IShopService direct,
        IShopContext customerShop = null, Services.Identity.CustomerContext customerContext = null)
        : base(service, direct, "shop-pos", "门店 POS")
    {
        _posService = service;
        _customerShop = customerShop;
        _customerContext = customerContext;
        _terminal.ItemDisplayBinding = new Binding(nameof(PosTerminal.DisplayName));
        _returnLine.ItemDisplayBinding = new Binding(nameof(eShop.Shop.API.PosReceiptLine.ProductName));
        _terminal.SelectedIndexChanged += async (_, _) =>
        {
            if (!_loadingTerminals)
                await RunAsync(TerminalChangedAsync);
        };
        _barcode.Completed += async (_, _) => await SubmitBarcodeAsync();
        _member.TextChanged += (_, _) => { _selectedMember = null; _memberStatus.Text = ""; _redeemPoints.Text = ""; };
        _redeemPoints.TextChanged += (_, _) => RenderCart();
        _coupon.TextChanged += (_, _) => { _selectedCoupon = null; _couponStatus.Text = ""; RenderCart(); };
    }

    public override void ApplyQueryAttributes(IDictionary<string, object> query)
    {
        _catalogShop = query.TryGetValue("catalog", out var entry) && entry is true &&
            query.TryGetValue("shopId", out var value) && int.TryParse(value?.ToString(), out var shop) ? shop : null;
        _customerScope = _customerContext?.Current.Scope;
        if (_catalogShop is not null)
            Shell.SetBackButtonBehavior(this, new BackButtonBehavior
            {
                Command = new Command(async () =>
                {
                    _closingCatalogPos = true;
                    try
                    {
                        _customerShop?.ClearShop();
                        await Navigation.PopAsync();
                    }
                    finally { _closingCatalogPos = false; }
                })
            });
        base.ApplyQueryAttributes(query);
    }

    private void OnCustomerContextChanged()
    {
        if (_catalogShop is null || _closingCatalogPos) return;
        if (_customerContext?.IsCurrent(_customerScope) == true &&
            _customerShop?.CurrentShopId == _catalogShop && _customerShop.CurrentShop?.IsStaff == true) return;
        Dispatcher.Dispatch(async () =>
        {
            if (_closingCatalogPos || Shell.Current?.CurrentPage != this) return;
            _closingCatalogPos = true;
            try { await Navigation.PopAsync(); }
            finally { _closingCatalogPos = false; }
        });
    }

    protected override bool PinExplicitShop => true;

    protected override void OnAppearing()
    {
        if (_customerContext is not null) _customerContext.Changed += OnCustomerContextChanged;
        Connectivity.Current.ConnectivityChanged += OnConnectivityChanged;
        base.OnAppearing();
        StartQueuePolling();
    }

    protected override void OnDisappearing()
    {
        if (_customerContext is not null) _customerContext.Changed -= OnCustomerContextChanged;
        _cameraScanner?.Close();
        CloseElectronicReceipt();
        Connectivity.Current.ConnectivityChanged -= OnConnectivityChanged;
        StopQueuePolling();
        base.OnDisappearing();
    }

    protected override bool OnBackButtonPressed()
    {
        if(_electronicReceiptOverlay is not null){CloseElectronicReceipt();return true;}
        if(Content is AdminNavigationHost workspace&&workspace.RestorePosChrome())return true;
        if (_cameraScanner?.IsVisible != true)
        {
            if (_catalogShop is not null) _customerShop?.ClearShop();
            return base.OnBackButtonPressed();
        }
        _cameraScanner.Close();
        return true;
    }

    private void OnConnectivityChanged(object sender, ConnectivityChangedEventArgs args)
    {
        if (args.NetworkAccess != NetworkAccess.Internet) return;
        Dispatcher.Dispatch(() =>
        {
            if (_syncLifetime is { } lifetime) _ = TryAutomaticSyncAsync(lifetime.Token);
        });
    }

    protected override void OnOperationCompleted()
    {
        UpdatePosFullView();
        if (_scans.Count > 0) _ = RunAsync(ScanAsync);
    }

    protected override void ResetShop()
    {
        _cameraScanner?.Close();
        _loadingTerminals = true;
        _terminal.ItemsSource = null;
        _loadingTerminals = false;
        _shift = null;
        _lastShift = null;
        _pending.Clear();
        _saleScope = null;
        _permissions = [];
        _syncResult = null;
        _knownBarcodes.Clear();
        _usingStockCache = false;
        _stockPanel.Children.Clear();
        _syncPanel.Children.Clear();
        _scans.Clear();
        _dayInitialized = false;
        _dayPanel.Children.Clear();
        _countedCash.Text = _countedCard.Text = _nextOpening.Text = _nextReason.Text = _nextCashier.Text = _cutover.Text = "";
        _cash.Text = _reportShift.Text = _qrCount.Text = _qrNote.Text = _receiptId.Text = _returnQuantity.Text = "";
        ResetSale();
    }

    private void ResetSale()
    {
        _cart.Clear();
        _overrides.Clear();
        _matches.Children.Clear();
        _scanStatus.Text = "";
        _summaryPanel.Children.Clear();
        _receipt = null;
        _receiptPanel.Children.Clear();
        _returnLine.ItemsSource = null;
        _customerPhone.Text = "";
        _member.Text = _coupon.Text = _barcode.Text = _received.Text = _redeemPoints.Text = "";
        _shiftStatus.Text = "";
        RenderCart();
    }

    protected override async Task LoadPageAsync(int page, CancellationToken ct)
    {
        if (!HasExplicitShop && FeatureVersion >= 19 && Role is ("Viewer" or "Accountant"))
        {
            Editor.Children.Add(Pair(Field("班次 ID", _reportShift),
                Action("查看班次 X/Z", "PosShiftSummary", token => ShowSummaryAsync(Positive(_reportShift.Text, "班次 ID"), token))));
            Editor.Children.Add(_summaryPanel);
            return;
        }
        if (!HasInventory && FeatureVersion >= 17 && Role is ("Owner" or "Cashier"))
        {
            Message("本店尚未完成库存期初，暂时不能收银。请店主先核对实存与成本、试算交割，再恢复正常营业。");
            if (Role == "Owner")
                Editor.Children.Add(Action("继续开店设置", "PosOpenInventoryOpening", async ct =>
                {
                    ct.ThrowIfCancellationRequested();
                    await Shell.Current.GoToAsync($"ShopInventoryOpening?shopId={CurrentOperationsShop.Id}&direct={CurrentOperationsShop.Direct.ToString().ToLowerInvariant()}");
                }));
            return;
        }
        if (FeatureVersion < 17 || Role is not ("Owner" or "Cashier"))
        {
            Message("当前店铺或角色无法使用 POS。POS 仅向店主和收银员开放。");
            return;
        }

        var session = await Get<PosSaleScope>("/pos/session", ct);
        ct.ThrowIfCancellationRequested();
        if (session.ShopId != CurrentOperationsShop.Id)
            throw new FormatException("当前 POS 返回的店铺与入口不一致。");
        var permissions = FeatureVersion >= 26 ? await Get<string[]>("/pos/permissions", ct) : [];
        ct.ThrowIfCancellationRequested();
        _saleScope = session;
        _permissions = permissions;
        if (!CanOverride) _overrides.Clear();
        RenderCart();
        await LoadLossAsync(ct);
        var terminals = await Get<PosTerminal[]>("/pos/terminals", ct);
        ct.ThrowIfCancellationRequested();
        var selected = Preferences.Default.Get(TerminalPreference, "");
        _loadingTerminals = true;
        _terminal.ItemsSource = terminals;
        _terminal.SelectedItem = terminals.FirstOrDefault(row => row.TerminalKey.ToString("N") == selected) ??
            (terminals.Length == 1 ? terminals[0] : null);
        _loadingTerminals = false;
        if (SelectedTerminal is { } activeTerminal)
            Preferences.Default.Set(TerminalPreference, activeTerminal.TerminalKey.ToString("N"));
        if (_shiftStatus.Parent is Layout oldShift) oldShift.Children.Remove(_shiftStatus);
        Editor.Children.Add(Pair(Field("终端", _terminal), _shiftStatus));
        if(FeatureVersion>=38 && !CurrentOperationsShop.Direct && CanWrite &&
            _permissions.Contains("pos.cashier",StringComparer.Ordinal))
        {
            Editor.Children.Add(Heading("核销自提"));
            Editor.Children.Add(Pair(Field("提货码",_pickupCode),WriteAction("确认核销","PosRedeemPickup",RedeemPickupAsync)));
            if(OperatingSystem.IsAndroid()||OperatingSystem.IsIOS())
                Editor.Children.Add(Action("扫提货码","PosScanPickup",ct=>OpenBarcodeCameraAsync(ct,member:false,pickup:true)));
        }
        if (Role == "Owner" && CanWrite)
        {
            Editor.Children.Add(Pair(Field("新终端名称", _terminalName), Field("仓库 ID", _warehouse)));
            Editor.Children.Add(Pair(Field("税率（小数）", _tax), Action("登记终端", "PosRegisterTerminal", RegisterTerminalAsync)));
        }
        Editor.Children.Add(Field(FeatureVersion >= 27 ? "开班期初现金" : "备用金或实点现金", _cash));
        Editor.Children.Add(WriteAction("开班", "PosOpenShift", OpenAsync));
        Editor.Children.Add(Action("查看班次 X/Z", "PosShiftSummary", SummaryAsync));
        if (CanClose && FeatureVersion >= 27)
            await AddDrawerControlsAsync(ct);
        else if (CanClose)
        {
            Editor.Children.Add(Field("实点手工扫码", _qrCount));
            Editor.Children.Add(Field("扫码差异说明", _qrNote));
            Editor.Children.Add(Pair(WriteAction("关班", "PosCloseShift", CloseAsync),
                WriteAction("关班后扫码对账", "PosQrReconcile", ReconcileQrAsync)));
        }
        Editor.Children.Add(_summaryPanel);
        AddQueuePanel();
        if (FeatureVersion >= 29)
            AddStockPanels();
        Editor.Children.Add(Heading("购物车"));
        var find = Action("查找商品", "PosFindProduct", ct => FindAsync(_barcode.Text, false, ct));
        var barcodeField = Field("商品条码、货号或名称", _barcode);
        if (OperatingSystem.IsAndroid() || OperatingSystem.IsIOS())
        {
            var actions = new HorizontalStackLayout { Spacing = 4, Children =
                { find, Action("扫一扫", "PosCameraScan", OpenBarcodeCameraAsync) } };
            var barcodeRow = new Grid { ColumnSpacing = 8, ColumnDefinitions =
                { new ColumnDefinition(GridLength.Star), new ColumnDefinition(GridLength.Auto) } };
            barcodeRow.Add(barcodeField);
            barcodeRow.Add(actions, 1, 0);
            Editor.Children.Add(barcodeRow);
        }
        else
            Editor.Children.Add(Pair(barcodeField, find));
        Editor.Children.Add(_scanStatus);
        Editor.Children.Add(_matches);
        Editor.Children.Add(_cartPanel);
        var findMember = Action("查询会员", "PosFindMember", ct => MemberAsync(false, ct));
        View memberActions = findMember;
        if (OperatingSystem.IsAndroid() || OperatingSystem.IsIOS())
            memberActions = new HorizontalStackLayout { Spacing = 8, Children =
                { findMember, Action("扫会员码", "PosScanMember", ct => OpenBarcodeCameraAsync(ct, member: true)) } };
        Editor.Children.Add(Pair(Field("会员码", _member), memberActions));
        Editor.Children.Add(WriteAction("登记会员", "PosRegisterMember", ct => MemberAsync(true, ct)));
        if (FeatureVersion >= 28)
        {
            Editor.Children.Add(Text($"获取本店会员码时使用店铺编号 {CurrentOperationsShop.Id}"));
            _customerPhone.Keyboard = Keyboard.Telephone;
            Editor.Children.Add(Field("已验证顾客手机号（会员码优先，可留空）", _customerPhone));
        }
        Editor.Children.Add(_memberStatus);
        Editor.Children.Add(Field($"抵扣积分（{PosPointPolicy.PointsPerYuan} 分抵 1 元）", _redeemPoints));
        Editor.Children.Add(Pair(Field("优惠券码", _coupon), Action("应用优惠券", "PosApplyCoupon", ApplyCouponAsync)));
        if (CanOverride && CanWrite)
            Editor.Children.Add(Pair(Field("券面额（有效期 7 天）", _discount), Action("发行单次券", "PosIssueCoupon", IssueCouponAsync)));
        Editor.Children.Add(_couponStatus);
        Editor.Children.Add(_total);
        Editor.Children.Add(WriteAction("结算", "PosPay", PayAsync));
        Editor.Children.Add(Heading("小票与退货"));
        Editor.Children.Add(Pair(Field("原单 ID", _receiptId), Action("查询小票", "PosReadReceipt", ReadReceiptAsync)));
        Editor.Children.Add(_receiptPanel);
        if (CanRefund)
        {
            Editor.Children.Add(Pair(Field("退货行", _returnLine), Field("退货数量", _returnQuantity)));
            Editor.Children.Add(WriteAction("原单退货", "PosRefund", RefundAsync));
        }
        Editor.Children.Add(Heading("小票打印与钱箱"));
        Editor.Children.Add(Pair(Field("设备", _hardware), Field("纸宽", _paper)));
        Editor.Children.Add(Field("Windows 打印机名称", _printer));
        Editor.Children.Add(Pair(Action("打印小票", "PosPrint", PrintAsync), WriteAction("测试钱箱", "PosDrawer", DrawerAsync)));
        Editor.Children.Add(Action("保存小票 PDF", "PosSavePdf", SavePdfAsync));
        await LoadShiftAsync(ct);
        EnsurePosViewModeButton();
        await RefreshStockPanelsAsync(ct);
        await RefreshQueuePanelAsync(ct);
    }

    private PosTerminal SelectedTerminal => _terminal.SelectedItem as PosTerminal;

    private async Task LoadShiftAsync(CancellationToken ct)
    {
        _shift = null;
        if (SelectedTerminal is { } terminal)
        {
            var state = await Get<PosActiveShift>($"/pos/terminals/{terminal.Id}/shift", ct);
            _shift = state.Shift;
            _lastShift = state.LastShiftId;
        }
        ct.ThrowIfCancellationRequested();
        ShowCurrentShift();
        if (_shift is not null)
            _lastShift = _shift.Id;
    }

    private Button WriteAction(string title, string id, Func<CancellationToken, Task> action)
    {
        var button = Action(title, id, action);
        button.IsEnabled = CanWrite;
        return button;
    }

    private async Task RegisterTerminalAsync(CancellationToken ct)
    {
        var warehouse = Positive(_warehouse.Text, "仓库 ID");
        var tax = Amount(_tax.Text, "税率", allowEmpty: true);
        var key = OperationKey("terminal", $"{_terminalName.Text}|{warehouse}|{tax}");
        var terminal = await Post<PosTerminalInput, PosTerminal>("/pos/terminals",
            new(key, _terminalName.Text ?? "", warehouse, tax), key.ToString("N"), ct);
        _pending.Remove("terminal");
        Preferences.Default.Set(TerminalPreference, terminal.TerminalKey.ToString("N"));
        await RefreshAsync(ct);
        Message("终端已登记。");
    }

    private async Task OpenAsync(CancellationToken ct)
    {
        var terminal = SelectedTerminal ?? throw new FormatException("请先选择终端。");
        var opening = Amount(_cash.Text, "备用金", allowEmpty: true);
        var key = OperationKey("open", $"{terminal.Id}|{opening}");
        _shift = await Post<PosOpenShift, PosShift>("/pos/shifts", new(key, terminal.Id, opening), key.ToString("N"), ct);
        _pending.Remove("open");
        _lastShift = _shift.Id;
        ShowCurrentShift();
        Message("开班成功。");
    }

    private void ShowCurrentShift() => _shiftStatus.Text = _shift is null ? "未开班" :
        $"营业中 · 班次 #{_shift.Id} · 收银员 {_shift.OpenedBy}";

    private async Task AddDrawerControlsAsync(CancellationToken ct)
    {
        var calendar = await Get<PosDayCut>("/pos/day-cut", ct);
        ct.ThrowIfCancellationRequested();
        if (!_dayInitialized)
        {
            _businessDay.Date = calendar.BusinessDay.ToDateTime(TimeOnly.MinValue);
            _dayInitialized = true;
        }
        Editor.Children.Add(Heading("关班与交接班"));
        Editor.Children.Add(Pair(Field("实点现金", _countedCash), Field("实点扫码", _qrCount)));
        Editor.Children.Add(Pair(Field("实点银行卡", _countedCard), Field("差异原因（有差异时必填）", _qrNote)));
        Editor.Children.Add(WriteAction("关班", "PosCloseShift", CloseAsync));
        Editor.Children.Add(Pair(Field("新班期初现金（留空承接实点）", _nextOpening), Field("调整期初原因", _nextReason)));
        Editor.Children.Add(Field("接班人 ID（留空为本人）", _nextCashier));
        Editor.Children.Add(WriteAction("交接班", "PosHandover", HandoverAsync));
        Editor.Children.Add(Heading("营业日日结"));
        Editor.Children.Add(Field("营业日", _businessDay));
        Editor.Children.Add(Pair(WriteAction("生成日结", "PosDayClose", token => ShowDayAsync(true, token)),
            Action("查看日结", "PosDayRead", token => ShowDayAsync(false, token))));
        Editor.Children.Add(Action("导出 CSV", "PosDayCsv", ExportDayAsync));
        if (Role == "Owner")
        {
            _cutover.Text = calendar.Cutover.ToString("HH:mm", CultureInfo.InvariantCulture);
            Editor.Children.Add(Pair(Field("营业日切换时间（北京时间 HH:mm）", _cutover),
                WriteAction("保存日切时间", "PosSaveDayCut", SaveDayCutAsync)));
        }
        Editor.Children.Add(_dayPanel);
    }

    private async Task EnsureCashSyncedAsync(long shift, CancellationToken ct)
    {
        await SyncCashAsync(ct);
        if ((await ReadQueueAsync(ct)).Any(row => row.Entry is null || row.Entry.Sale.ShiftId == shift))
            throw new FormatException("该班次仍有待入账或待核对的现金单，请先处理再关班。");
    }

    private async Task<PosCloseShift> ConfirmDrawerAsync(long shift, string title, CancellationToken ct)
    {
        await EnsureCashSyncedAsync(shift, ct);
        var input = new PosCloseShift(Amount(_countedCash.Text, "实点现金"), Amount(_qrCount.Text, "实点扫码"),
            _qrNote.Text?.Trim(), Amount(_countedCard.Text, "实点银行卡"));
        var current = await Get<PosShiftSummary>($"/pos/shifts/{shift}/summary", ct);
        ct.ThrowIfCancellationRequested();
        var cash = new PosDrawerAmount(current.ExpectedCash, input.CountedCash.Value);
        var qr = new PosDrawerAmount(current.QrSales - current.QrRefunds, input.CountedQr.Value);
        var card = new PosDrawerAmount(current.CardSales - current.CardRefunds, input.CountedCard.Value);
        if ((cash.Difference != 0 || qr.Difference != 0 || card.Difference != 0) && string.IsNullOrWhiteSpace(input.Note))
            throw new FormatException("存在差异，请先填写差异原因。");
        var ok = await DisplayAlertAsync(title, $"{DrawerLine("现金", cash)}\n{DrawerLine("扫码", qr)}\n{DrawerLine("银行卡", card)}"
            + (string.IsNullOrWhiteSpace(input.Note) ? "" : $"\n原因 {input.Note}"), "确认", "取消");
        ct.ThrowIfCancellationRequested();
        return ok ? input with {ExpectedRevision=current.Revision} : null;
    }

    private async Task CloseAsync(CancellationToken ct)
    {
        RequireLossOnline();
        var shift = RequireShift();
        if (FeatureVersion >= 27)
        {
            var input = await ConfirmDrawerAsync(shift, "确认关班", ct);
            if (input is null) return;
            var fingerprint = ShopRegistrationService.OperationFingerprint(input);
            var requestKey = OperationKey("close", $"{shift}|{fingerprint}");
            var result = await Post<PosCloseShift, PosShift>($"/pos/shifts/{shift}/close", input, requestKey.ToString("N"), ct);
            await ShowClosedAsync(shift, result.LossWarnings, ct);
            return;
        }
        await EnsureCashSyncedAsync(shift, ct);
        var counted = Amount(_cash.Text, "实点现金");
        var qr = ReadQrCheck(allowMissing: true);
        var key = OperationKey("close", $"{shift}|{counted}|{qr.CountedQr}|{qr.Note}");
        var closed = await Post<PosCloseShift, PosShift>($"/pos/shifts/{shift}/close", new(counted, qr.CountedQr, qr.Note), key.ToString("N"), ct);
        await ShowClosedAsync(shift, closed.LossWarnings, ct);
    }

    private async Task ShowClosedAsync(long shift, string[] warnings, CancellationToken ct)
    {
        _pending.Remove("close");
        _shift = null;
        _shiftStatus.Text = $"已关班 · 班次 #{shift}";
        await SummaryAsync(ct);
        Message(WithLossWarnings("关班成功。", warnings));
    }

    private async Task HandoverAsync(CancellationToken ct)
    {
        RequireLossOnline();
        var shift = RequireShift();
        decimal? opening = string.IsNullOrWhiteSpace(_nextOpening.Text) ? null : Amount(_nextOpening.Text, "新班期初现金");
        Guid? cashier = null;
        if (!string.IsNullOrWhiteSpace(_nextCashier.Text))
        {
            if (!Guid.TryParse(_nextCashier.Text, out var parsed) || parsed == Guid.Empty)
                throw new FormatException("接班人 ID 无效。");
            cashier = parsed;
        }
        var close = await ConfirmDrawerAsync(shift, "确认交接班", ct);
        if (close is null) return;
        var reason = _nextReason.Text?.Trim();
        var input = new PosShiftHandover(Guid.Empty, close, opening, reason, cashier);
        var key = OperationKey("handover", $"{shift}|{ShopRegistrationService.OperationFingerprint(input)}");
        var result = await Post<PosShiftHandover, PosShiftHandoverResult>($"/pos/shifts/{shift}/handover",
            input with { NextShiftKey = key }, key.ToString("N"), ct);
        _pending.Remove("handover");
        var next = result.Opened;
        _lastShift = next.Id;
        _shift = next.OpenedBy == _saleScope.Cashier ? next : null;
        _countedCash.Text = _countedCard.Text = _qrCount.Text = _qrNote.Text = _nextOpening.Text = _nextReason.Text = _nextCashier.Text = "";
        _shiftStatus.Text = $"已交接 · 新班次 #{next.Id} · 收银员 {next.OpenedBy}";
        RenderDrawer(result.Closed);
        Message(WithLossWarnings("交接班成功。", result.LossWarnings));
    }

    private string SelectedDay() => _businessDay.Date?.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)
        ?? throw new FormatException("请选择营业日。");

    private async Task ShowDayAsync(bool close, CancellationToken ct)
    {
        var day = SelectedDay();
        if (close && !await DisplayAlertAsync("确认日结", $"生成 {day} 的只读快照。日结后该营业日停止开班。", "日结", "取消"))
            return;
        ct.ThrowIfCancellationRequested();
        var path = $"/pos/days/{day}";
        var row = close ? await Post<object, PosDaySnapshot>(path, null, OperationKey("day-close", day).ToString("N"), ct)
            : await Get<PosDaySnapshot>(path, ct);
        if (close) _pending.Remove("day-close");
        _dayPanel.Children.Clear();
        _dayPanel.Children.Add(Text($"{row.BusinessDay:yyyy-MM-dd} · 班次 {row.Shifts} · 订单 {row.Tenders.Sum(t => t.Orders)}"
            + $" · 销售 {Money(row.Tenders.Sum(t => t.Sales))} · 退款 {Money(row.Tenders.Sum(t => t.Refunds))}"
            + $" · 差异合计 {Money(row.Tenders.Sum(t => t.Difference))}", "PosDayTotals"));
        foreach (var tender in row.Tenders)
        {
            var name = tender.Method switch { "Cash" => "现金", "AggregateQr" => "扫码", _ => "银行卡" };
            _dayPanel.Children.Add(Text($"{name} · 销售 {Money(tender.Sales)} · 退款 {Money(tender.Refunds)}"
                + $" · 净额 {Money(tender.Net)} · 差异 {Money(tender.Difference)}"));
        }
        if (row.LegacyShifts != 0)
            _dayPanel.Children.Add(Text($"含 {row.LegacyShifts} 个旧版班次，差异合计仅包含有完整关班快照的班次。"));
    }

    private async Task ExportDayAsync(CancellationToken ct)
    {
        var day = SelectedDay();
        using var stream = new MemoryStream(await DownloadPos($"/pos/days/{day}/csv", ct));
        var fileName = $"pos-day-{day}.csv";
#if ANDROID
        // The picker returns a content URI, which need not have a filesystem path.
        var activity = Microsoft.Maui.ApplicationModel.Platform.CurrentActivity as MainActivity
            ?? throw new FormatException("无法打开系统文件选择器。");
        try
        {
            if (await activity.SavePosCsvAsync(fileName, stream, ct))
                Message("CSV 已保存。");
        }
        catch (Exception error) when (error is not OperationCanceledException)
        {
            throw new FormatException("CSV 保存失败，请重试。", error);
        }
#else
        var result = await CommunityToolkit.Maui.Storage.FileSaver.Default.SaveAsync(fileName, stream, ct);
        if (result.IsSuccessful) Message("CSV 已保存。");
        else if (result.Exception is not OperationCanceledException) throw new FormatException("CSV 保存失败，请重试。");
#endif
    }

    private async Task SaveDayCutAsync(CancellationToken ct)
    {
        if (!TimeOnly.TryParseExact(_cutover.Text, "HH:mm", CultureInfo.InvariantCulture, DateTimeStyles.None, out var cutover))
            throw new FormatException("日切时间请填写 HH:mm。");
        var key = OperationKey("day-cut", cutover.ToString("HH:mm", CultureInfo.InvariantCulture));
        var calendar = await Put<PosDayCutChange, PosDayCut>("/pos/day-cut", new(cutover), ct, key.ToString("N"));
        _pending.Remove("day-cut");
        _businessDay.Date = calendar.BusinessDay.ToDateTime(TimeOnly.MinValue);
        Message("日切时间已保存，对新开班次生效。");
    }

    private static string DrawerLine(string name, PosDrawerAmount amount) =>
        $"{name} · 应点 {Money(amount.Expected)} · 实点 {Money(amount.Counted)} · 差异 {Money(amount.Difference)}";

    private void RenderDrawer(PosShiftCloseSnapshot drawer)
    {
        _summaryPanel.Children.Clear();
        _summaryPanel.Children.Add(Text($"Z 关班 · 班次 #{drawer.ShiftId} · 营业日 {drawer.BusinessDay:yyyy-MM-dd}\n"
            + $"{DrawerLine("现金", drawer.Cash)}\n{DrawerLine("扫码", drawer.Qr)}\n{DrawerLine("银行卡", drawer.Card)}"
            + (drawer.Reason is null ? "" : $"\n原因 {drawer.Reason}"), "PosDrawerSnapshot"));
    }

    private PosQrReconcile ReadQrCheck(bool allowMissing = false) => new(
        allowMissing && string.IsNullOrWhiteSpace(_qrCount.Text) ? null : Amount(_qrCount.Text, "实点手工扫码"),
        _qrNote.Text?.Trim());

    private async Task ReconcileQrAsync(CancellationToken ct)
    {
        var shift = _lastShift ?? throw new FormatException("当前终端没有可对账的班次。");
        var qr = ReadQrCheck();
        var key = OperationKey("qr-reconcile", $"{shift}|{qr.CountedQr}|{qr.Note}");
        await Post<PosQrReconcile, PosShiftSummary>($"/pos/shifts/{shift}/qr-reconcile", qr, key.ToString("N"), ct);
        _pending.Remove("qr-reconcile");
        await SummaryAsync(ct);
        Message("扫码对账已记录。");
    }

    private Task SummaryAsync(CancellationToken ct) =>
        ShowSummaryAsync(_lastShift ?? throw new FormatException("当前终端没有可查看的班次。"), ct);

    private async Task ShowSummaryAsync(long shift, CancellationToken ct)
    {
        var row = await Get<PosShiftSummary>($"/pos/shifts/{shift}/summary", ct);
        if (row.CloseSnapshot is { } drawer)
        {
            RenderDrawer(drawer);
            return;
        }
        _summaryPanel.Children.Clear();
        _summaryPanel.Children.Add(Text($"{(row.ClosedOnUtc.HasValue ? "Z 关班" : "X 班中")} · 班次 #{row.Id}\n"
            + $"备用金 {Money(row.OpeningCash)} · 现金销售/退款 {Money(row.CashSales)} / {Money(row.CashRefunds)}\n"
            + $"银行卡 {Money(row.CardSales)} / {Money(row.CardRefunds)} · 扫码 {Money(row.QrSales)} / {Money(row.QrRefunds)}\n"
            + $"应点 {Money(row.ExpectedCash)} · 实点 {row.CountedCash?.ToString("0.0000") ?? "—"}"
            + (row.CountedCash is { } cash ? $" · 差异 {Money(cash - row.ExpectedCash)}" : ""), "PosShiftTotals"));
        var qr = Text($"手工扫码销售 / 退款 {Money(row.ManualQrSales)} / {Money(row.ManualQrRefunds)}\n"
            + $"应点 {Money(row.ExpectedQr)} · 实点 {row.CountedQr?.ToString("0.0000") ?? "—"}"
            + (row.QrDifference is { } difference ? $" · 差异 {Money(difference)}" : "")
            + (string.IsNullOrWhiteSpace(row.QrNote) ? "" : $"\n说明 {row.QrNote}"), "PosShiftQrTotals");
        if (row.QrDifference is not null and not 0)
            qr.FontAttributes = FontAttributes.Bold;
        _summaryPanel.Children.Add(qr);
    }

    private async Task SubmitBarcodeAsync()
    {
        if (_saleScope is null || string.IsNullOrWhiteSpace(_barcode.Text))
            return;
        _scans.Enqueue(_barcode.Text);
        _barcode.Text = "";
        _barcode.Focus();
        await RunAsync(ScanAsync);
    }

    private bool _scanMember;
    private bool _scanPickup;

    private Task OpenBarcodeCameraAsync(CancellationToken ct) => OpenBarcodeCameraAsync(ct, member: false);

    private async Task OpenBarcodeCameraAsync(CancellationToken ct, bool member,bool pickup=false)
    {
        if ((!pickup&&_saleScope is null) || _cameraScanner?.IsVisible == true)
            return;

        var granted = await BarcodeScanning.Methods.AskForRequiredPermissionAsync();
        ct.ThrowIfCancellationRequested();
        if (!granted)
        {
            if (member)
            {
                await DisplayAlertAsync("需要相机权限", "请在系统设置中允许相机，或继续手输会员码。", "继续输入");
                if (!ct.IsCancellationRequested) _member.Focus();
                return;
            }
            _scanStatus.Text = "相机权限未开启。可在系统设置中允许相机，或继续手动输入。";
            var useGallery = await DisplayAlertAsync("需要相机权限", _scanStatus.Text, "从相册选择", "继续输入");
            ct.ThrowIfCancellationRequested();
            if (!useGallery)
            {
                if(pickup)_pickupCode.Focus();
                else _barcode.Focus();
                return;
            }
        }

        if (_cameraScanner is null)
        {
            _cameraScanner = new BarcodeScannerView { IsVisible = false, ZIndex = 100 };
            _cameraScanner.BarcodeDetected += async value =>
            {
                if(_scanPickup)
                {
                    _pickupCode.Text=value;
                    await RunAsync(RedeemPickupAsync);
                    return;
                }
                if (_scanMember)
                {
                    var code = PosBarcode.Normalize(value);
                    if (!IsLinkedMemberCode(code))
                    {
                        _memberStatus.Text = "未识别到店铺会员码，请重扫或手动输入。";
                        _member.Focus();
                        return;
                    }
                    _member.Text = code.ToUpperInvariant();
                    await RunAsync(token => MemberAsync(false, token));
                    return;
                }
                _barcode.Text = value;
                await SubmitBarcodeAsync();
            };
            _cameraScanner.CameraError += async _ => await DisplayAlertAsync("扫码",
                "无法使用相机或读取图片。可从相册选择图片，或取消后手动输入。", "确定");
            _cameraScanner.ImageBarcodeNotFound += async () => await DisplayAlertAsync("扫码",
                "图片中未找到条码，请换一张图片。", "确定");
            PageSurface.Children.Add(_cameraScanner);
        }

        _scanMember = member;
        _scanPickup = pickup;
        if (member) _member.Unfocus();
        else if(pickup)_pickupCode.Unfocus();
        else _barcode.Unfocus();
        _cameraScanner.Open(useCamera: granted);
    }

    private async Task RedeemPickupAsync(CancellationToken ct)
    {
        if(SelectedTerminal is not { } terminal)
            throw new InvalidOperationException("请选择本店终端。");
        var receipt=await Post<PosPickupInput,PosPickupResult>("/pos/pickup/redeem",
            new(_pickupCode.Text??"",terminal.Id),null,ct);
        _pickupCode.Text="";
        ShowElectronicReceipt(receipt.OrderNumber,_posService.ElectronicReceiptUrl(CurrentOperationsShop,receipt.ElectronicToken));
    }

    private async Task ScanAsync(CancellationToken ct)
    {
        while (_scans.TryDequeue(out var code))
        {
            if (FeatureVersion >= 28 && IsLinkedMemberCode(code))
            {
                _member.Text = code.ToUpperInvariant();
                await MemberAsync(false, ct);
                continue;
            }
            await FindAsync(code, true, ct);
        }
    }

    private static bool IsLinkedMemberCode(string code) =>
        code.Length == 32 && code.StartsWith("M-", StringComparison.OrdinalIgnoreCase) &&
        code.AsSpan(2).IndexOfAnyExcept("0123456789abcdefABCDEF") < 0;

    private async Task FindAsync(string code, bool scanner, CancellationToken ct)
    {
        var query = PosBarcode.Normalize(code);
        PosProduct[] found;
        try
        {
            var path = "/pos/products?query=" + Uri.EscapeDataString(query);
            if (FeatureVersion >= 29 && SelectedTerminal is { } terminal)
                path += $"&terminalId={terminal.Id}";
            found = await Get<PosProduct[]>(path, ct);
            _usingStockCache = false;
            if (FeatureVersion >= 29 && SelectedTerminal is { } onlineTerminal)
                await _stockCache.RememberAsync(_saleScope, CurrentOperationsShop.Direct, onlineTerminal.Id, found, ct);
        }
        catch (Exception error) when ((scanner || FeatureVersion >= 29) && IsTemporary(error, ct))
        {
            if (FeatureVersion >= 29 && SelectedTerminal is { } cachedTerminal)
            {
                _usingStockCache = true;
                found = (await _stockCache.MatchAsync(_saleScope, CurrentOperationsShop.Direct, cachedTerminal.Id, query, ct))
                    .Select(row => row.Product).ToArray();
            }
            else
                found = _knownBarcodes.TryGetValue(query, out var cached) ? [cached] : [];
        }
        ct.ThrowIfCancellationRequested();
        _matches.Children.Clear();
        _scanStatus.Text = _usingStockCache ? "离线库存缓存可能过期，补传时由服务器复核。" : "";
        var exact = found.Where(item => string.Equals(item.Barcode, query, StringComparison.OrdinalIgnoreCase) ||
            string.Equals(item.Sku, query, StringComparison.OrdinalIgnoreCase)).ToArray();
        if (scanner && exact.Length == 1)
        {
            if (!await CheckDuplicateScanAsync(query, exact[0], ct))
                return;
            _knownBarcodes[query] = exact[0];
            AddProduct(exact[0]);
            return;
        }
        _knownBarcodes.Remove(query);
        if (found.Length == 0 || scanner && exact.Length == 0)
            _scanStatus.Text = _usingStockCache ? "离线库存缓存可能过期；缓存中未找到匹配商品。" : "未找到商品。";
        else if (scanner && exact.Length > 1)
            _scanStatus.Text = "条码匹配多个商品，请手工选择。";
        foreach (var item in found)
            _matches.Children.Add(Action($"添加 {item.Name} · {Money(item.Price)}", $"PosProduct{item.Id}",
                _ => { AddProduct(item); return Task.CompletedTask; }));
    }

    private void AddProduct(PosProduct item)
    {
        _cart[item.Id] = (item, _cart.TryGetValue(item.Id, out var row) ? row.Quantity + 1 : 1);
        if (!_usingStockCache && item.ReorderPoint > 0 && item.Available is { } quantity && quantity < item.ReorderPoint)
            _scanStatus.Text = $"低库存 · {item.Name} · 可用 {quantity:0.####}，阈值 {item.ReorderPoint:0.####}";
        RenderCart();
    }

    private void RenderCart()
    {
        _cartPanel.Children.Clear();
        foreach (var item in _cart.Values)
        {
            var remove = Action("减一件", $"PosRemove{item.Product.Id}", _ =>
            {
                if (item.Quantity == 1)
                {
                    _cart.Remove(item.Product.Id);
                    _overrides.Remove(item.Product.Id);
                }
                else _cart[item.Product.Id] = (item.Product, item.Quantity - 1);
                RenderCart();
                return Task.CompletedTask;
            });
            View actions = remove;
            if (CanOverride)
                actions = Pair(remove, WriteAction("改价", $"PosPriceOverride{item.Product.Id}", ct => OverridePriceAsync(item.Product, ct)));
            _cartPanel.Children.Add(Pair(Text($"{item.Product.Name} × {item.Quantity} · {Money(UnitPrice(item.Product) * item.Quantity)}"), actions));
        }
        _total.Text = $"商品合计 {Money(Subtotal)} · 优惠 {Money(Discount)} · 应收 {Money(Subtotal - Discount)}";
    }

    private async Task OverridePriceAsync(PosProduct product, CancellationToken ct)
    {
        var price = await DisplayPromptAsync("改价", $"设置 {product.Name} 的本单单价。留空恢复商品单价。",
            "应用", "取消", keyboard: Keyboard.Numeric, initialValue: Money(UnitPrice(product)));
        ct.ThrowIfCancellationRequested();
        if (price is null) return;
        if (string.IsNullOrWhiteSpace(price)) _overrides.Remove(product.Id);
        else _overrides[product.Id] = Amount(price, "单价");
        RenderCart();
    }

    private decimal UnitPrice(PosProduct product) => _overrides.GetValueOrDefault(product.Id, product.Price);
    private decimal Subtotal => _cart.Values.Sum(item => item.Quantity * UnitPrice(item.Product));
    private decimal Discount => CouponDiscount + (long.TryParse(_redeemPoints.Text, NumberStyles.None, CultureInfo.InvariantCulture, out var points)
        ? PosPointPolicy.Discount(points) : 0);
    private decimal CouponDiscount => _selectedCoupon?.Discount ?? 0;

    private async Task MemberAsync(bool create, CancellationToken ct)
    {
        var code = PosBarcode.Normalize(_member.Text);
        if (create)
        {
            var key = OperationKey("member", code);
            _selectedMember = await Post<PosMemberInput, PosMember>("/pos/members", new(code), key.ToString("N"), ct);
            _pending.Remove("member");
        }
        else
            _selectedMember = await Get<PosMember>("/pos/members/" + Uri.EscapeDataString(code), ct);
        _memberStatus.Text = $"会员 {_selectedMember.Code} · 积分 {_selectedMember.Balance}";
    }

    private async Task ApplyCouponAsync(CancellationToken ct)
    {
        var code = PosBarcode.Normalize(_coupon.Text);
        _selectedCoupon = null;
        RenderCart();
        _selectedCoupon = code.Length == 34 && code.StartsWith("G-", StringComparison.OrdinalIgnoreCase) &&
            Guid.TryParseExact(code.AsSpan(2), "N", out _)
            ? await Post<PosCouponQuote, PosCouponInfo>("/pos/coupons/quote",
                new(code, _selectedMember?.Code, _cart.Values.Select(row => new PosSaleLine(row.Product.Id, row.Quantity)).ToArray()),
                Guid.NewGuid().ToString("N"), ct)
            : await Get<PosCouponInfo>("/pos/coupons/" + Uri.EscapeDataString(code), ct);
        _couponStatus.Text = $"已应用优惠券 · 抵扣 {Money(CouponDiscount)}";
        RenderCart();
    }

    private async Task IssueCouponAsync(CancellationToken ct)
    {
        var code = PosBarcode.Normalize(_coupon.Text);
        var discount = Amount(_discount.Text, "券面额");
        var key = OperationKey("coupon", $"{code}|{discount}");
        var expiry = new DateTimeOffset(DateTime.UtcNow.Date.AddDays(8), TimeSpan.Zero);
        await Post<PosCouponInput, PosCouponInfo>("/pos/coupons", new(code, discount, expiry), key.ToString("N"), ct);
        _pending.Remove("coupon");
        await ApplyCouponAsync(ct);
    }

    private async Task PayAsync(CancellationToken ct)
    {
        var shift = RequireShift();
        var saleTerminal = SelectedTerminal;
        var saleTarget = CurrentOperationsShop;
        var saleScope = _saleScope;
        var points = string.IsNullOrWhiteSpace(_redeemPoints.Text) ? 0 : Positive(_redeemPoints.Text, "抵扣积分");
        if (points > 0 && (_selectedMember is null || _selectedMember.Balance < points))
            throw new FormatException("请确认会员及可用积分。");
        var total = Subtotal - Discount;
        CheckOfflineLossSale();
        if (_cart.Count == 0 || total <= 0)
            throw new FormatException("请添加商品，并检查优惠金额。");
        if ((!string.IsNullOrWhiteSpace(_member.Text) && _selectedMember is null) ||
            (!string.IsNullOrWhiteSpace(_coupon.Text) && _selectedCoupon is null))
            throw new FormatException("请先确认会员和优惠券。");
        var choice = await DisplayActionSheetAsync($"应收 {Money(total)} · 选择付款方式", "取消", null,
            "现金", "银行卡", "手工扫码");
        ct.ThrowIfCancellationRequested();
        _method.SelectedIndex = Array.IndexOf(new[] { "现金", "银行卡", "手工扫码" }, choice);
        if (_method.SelectedIndex < 0) return;
        var method = (PosPaymentMethod)_method.SelectedIndex;
        var provider = await DisplayActionSheetAsync("付款记录方式", "取消", null, "Manual", "Sandbox");
        ct.ThrowIfCancellationRequested();
        _provider.SelectedIndex = Array.IndexOf(new[] { "Manual", "Sandbox" }, provider);
        if (_provider.SelectedIndex < 0) return;
        var lines = _cart.Values.OrderBy(row => row.Product.Id)
            .Select(row => new PosSaleLine(row.Product.Id, row.Quantity,
                _overrides.TryGetValue(row.Product.Id, out var price) ? price : null)).ToArray();
        var stockOffline = FeatureVersion >= 29 && (_usingStockCache || Connectivity.Current.NetworkAccess == NetworkAccess.None);
        if (stockOffline)
        {
            if (method != PosPaymentMethod.Cash || provider != "Manual" || _selectedMember is not null || _selectedCoupon is not null ||
                !string.IsNullOrWhiteSpace(_customerPhone.Text) || points > 0 || _overrides.Count != 0)
                throw new FormatException("离线只支持无会员、无优惠、原价的手工现金单。");
            await EnsureOfflineStockAsync(lines, ct);
        }
        var received = total;
        PosQr qr = null;
        string reference = null;
        if (method == PosPaymentMethod.Cash)
        {
            var cash = await DisplayPromptAsync("现金收款", $"应收 {Money(total)}", "确认收款", "取消",
                keyboard: Keyboard.Numeric, initialValue: string.IsNullOrWhiteSpace(_received.Text) ? Money(total) : _received.Text);
            if (cash is null)
                return;
            received = Amount(cash, "实收");
        }
        if (provider == "Manual" && method == PosPaymentMethod.AggregateQr)
        {
            var draft = new PosSaleInput(Guid.Empty, shift, lines, new(provider, method.ToString(), total),
                _selectedMember?.Code, _selectedCoupon?.Code, total, points);
            var draftKey = OperationKey("qr-draft", ShopRegistrationService.OperationFingerprint(draft));
            var confirmation = await ConfirmManualQrAsync(total, draftKey, ct);
            if (confirmation is null)
                return;
            (qr, reference, received) = confirmation.Value;
        }
        ct.ThrowIfCancellationRequested();
        _received.Text = Money(received);
        var request = new PosSaleInput(Guid.Empty, shift,
            lines,
            new(provider, method.ToString(), received, qr?.FundAccountId, reference, qr?.Id),
            _selectedMember?.Code, _selectedCoupon?.Code, total, points, saleScope)
        {
            CustomerPhone = FeatureVersion >= 28 && !string.IsNullOrWhiteSpace(_customerPhone.Text)
                ? _customerPhone.Text.Trim() : null
        };
        var queueable = request.Tender is { Provider: "Manual", Method: "Cash" } &&
            request.MemberCode is null && request.CustomerPhone is null && request.CouponCode is null && request.RedeemPoints == 0 && _overrides.Count == 0;
        if (queueable)
            request = request with { TerminalId = saleTerminal.Id, TerminalKey = saleTerminal.TerminalKey };
        var key = OperationKey("sale", ShopRegistrationService.OperationFingerprint(request));
        request = request with { SaleKey = key };
        ApiReceipt receipt;
        if (queueable)
        {
            var sendNow = !stockOffline && Connectivity.Current.NetworkAccess != NetworkAccess.None &&
                await PosCashQueue.Sender.WaitAsync(0, ct);
            (ApiReceipt Receipt, bool Permanent) result = default;
            try
            {
                var item = await _cashQueue.StoreAsync(request, saleTarget.Direct, ct);
                System.Diagnostics.Trace.TraceInformation("POS queue stored {0} terminal {1}", key, item.Entry.TerminalId);
                if (sendNow && !item.NeedsReview) result = await SubmitQueuedAsync(item, saleTarget, ct);
                else if (item.NeedsReview) result = (null, true);
            }
            finally { if (sendNow) PosCashQueue.Sender.Release(); }
            receipt = result.Receipt;
            await RefreshQueuePanelAsync(ct);
            if (receipt is null)
            {
                if (result.Permanent)
                {
                    CompleteCheckout();
                    Message("现金单已转入待核对，原单已保存。");
                }
                else MarkCashPending();
                return;
            }
        }
        else
        {
            receipt = await SendSaleAsync(request, ct);
            await DebitStockCacheAsync(request, CurrentOperationsShop.Direct, ct);
        }
        ct.ThrowIfCancellationRequested();
        CompleteCheckout();
        ShowReceipt(receipt);
        await RefreshStockPanelsAsync(ct);
        Message(WithLossWarnings($"销售已入账 · 找零 {Money(receipt.ChangeDue)}" +
            (receipt.ReferenceRepeated ? " · 此参考号已在本店使用，请核对。" : ""), receipt.LossWarnings));
        if(receipt.ElectronicToken is not null)OpenElectronicReceipt(receipt);
    }

    private void MarkCashPending()
    {
        CompleteCheckout();
        Message("现金单已保存到本机，等待联网入账。请勿重复开单。");
    }

    private void CompleteCheckout()
    {
        _lossScanTimes.Clear();
        _pendingLossScan = null;
        _pending.Remove("sale");
        _pending.Remove("qr-draft");
        _cart.Clear();
        _overrides.Clear();
        _coupon.Text = _member.Text = _received.Text = _redeemPoints.Text = _customerPhone.Text = "";
        RenderCart();
    }

    private Task<ApiReceipt> SendSaleAsync(PosSaleInput sale, CancellationToken ct) =>
        Post<PosSaleInput, ApiReceipt>("/pos/sales", sale, sale.SaleKey.ToString("N"), ct);

    private static bool IsTemporary(Exception error, CancellationToken ct) => !ct.IsCancellationRequested &&
        (error is HttpRequestException or OperationCanceledException ||
         error is ShopOperationsRequestException response && (int)response.Status >= 500);

    private async Task<(PosQr Qr, string Reference, decimal Received)?> ConfirmManualQrAsync(decimal total, Guid draftKey, CancellationToken ct)
    {
        var qrs = await Get<PosQr[]>("/pos/payment-qrs?usable=true", ct);
        if (qrs.Length == 0)
            throw new FormatException("本店没有启用的商户收款码。");
        var options = qrs.Select(qr => $"{qr.Name} · {qr.AccountMask} · #{qr.Id}").ToArray();
        var selected = qrs.Length == 1 ? 0 : Array.IndexOf(options,
            await DisplayActionSheetAsync("选择本店商户收款码", "取消", null, options));
        if (selected < 0)
            return null;
        var qr = qrs[selected];
        var image = await DownloadPosQr(qr.Id, ct);
        var reference = new Entry { MaxLength = 80, AutomationId = "PosQrReference" };
        var amount = Input("PosQrAmount", true);
        var result = new TaskCompletionSource<(PosQr, string, decimal)?>(TaskCreationOptions.RunContinuationsAsynchronously);
        var confirm = new Button { Text = "确认已收款", IsEnabled = false, AutomationId = "PosQrConfirm" };
        var cancel = new Button { Text = "取消" };
        var error = Text("");
        var panel = new ScrollView { WidthRequest = 460, HeightRequest = 560,
            HorizontalOptions = LayoutOptions.Center, VerticalOptions = LayoutOptions.Center, Content = new VerticalStackLayout { Padding = 24, Spacing = 8, Children =
            {
                Heading($"应收 {Money(total)}"),
                Text($"待确认单 {draftKey.ToString("N")[..12].ToUpperInvariant()} · 班次 #{RequireShift()}"),
                Text($"{qr.MerchantName} · 尾号 {qr.AccountMask}"),
                new Image { Source = ImageSource.FromStream(() => new MemoryStream(image, writable: false)),
                    WidthRequest = 230, HeightRequest = 230, HorizontalOptions = LayoutOptions.Start },
                Text("请在本店商户应用核对实际到账。顾客截图不能作为收款依据。"),
                Field("商户到账参考号", reference), Field("实际到账金额", amount), error, Pair(confirm, cancel)
            } }
        };
        panel.SetAppThemeColor(BackgroundColorProperty, Colors.White, Color.FromArgb("#202020"));
        var overlay = new Grid { BackgroundColor = Color.FromArgb("#80000000"), Children = { panel } };
        reference.TextChanged += (_, _) => confirm.IsEnabled = !string.IsNullOrWhiteSpace(reference.Text);
        confirm.Clicked += (_, _) =>
        {
            if (!decimal.TryParse(amount.Text, NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out var actual) || actual != total)
            {
                error.Text = "实际到账金额须与本单应收一致。";
                return;
            }
            if (reference.Text?.Trim() is not { Length: > 0 and <= 80 } entered || entered.Any(char.IsControl))
            {
                error.Text = "请填写 1–80 字符的到账参考号。";
                return;
            }
            result.TrySetResult((qr, entered, actual));
        };
        cancel.Clicked += (_, _) => result.TrySetResult(null);
        using var registration = ct.Register(() => result.TrySetCanceled(ct));
        PageSurface.Children.Add(overlay);
        try { return await result.Task; }
        finally { PageSurface.Children.Remove(overlay); }
    }

    private async Task ReadReceiptAsync(CancellationToken ct)
    {
        var id = Positive(_receiptId.Text, "原单 ID");
        ShowReceipt(await Get<ApiReceipt>($"/pos/sales/{id}/receipt", ct));
    }

    private void ShowReceipt(ApiReceipt receipt)
    {
        _receipt = receipt;
        _receiptId.Text = receipt.OrderId.ToString(CultureInfo.InvariantCulture);
        _returnLine.ItemsSource = receipt.Lines;
        _returnLine.SelectedIndex = receipt.Lines.Length > 0 ? 0 : -1;
        _receiptPanel.Children.Clear();
        _receiptPanel.Children.Add(Heading($"{receipt.ShopName} · {receipt.ReceiptNumber}"));
        _receiptPanel.Children.Add(Text($"{receipt.Terminal} · {receipt.CreatedOnUtc:yyyy-MM-dd HH:mm} UTC"));
        foreach (var line in receipt.Lines)
            _receiptPanel.Children.Add(Text($"{line.ProductName} × {line.Quantity} · {Money(line.Amount)}"));
        _receiptPanel.Children.Add(Text($"优惠 {Money(receipt.Discount)} · 税 {Money(receipt.Tax)} · 合计 {Money(receipt.Amount)}\n"
            + $"{(receipt.Reference is null ? receipt.Method : "手工扫码")} · 实收 {Money(receipt.Received)} · 找零 {Money(receipt.ChangeDue)} · 累计退款 {Money(receipt.RefundedAmount)}"
            + (receipt.Reference is { } reference ? $"\n到账参考号 {reference}" : ""),
            "PosReceiptTotals"));
        if (receipt.ElectronicToken is not null)
        {
            _receiptPanel.Children.Add(Heading("电子小票"));
            _receiptPanel.Children.Add(Action("显示电子小票二维码","PosViewElectronicReceipt",
                _=>{OpenElectronicReceipt(receipt);return Task.CompletedTask;}));
        }
        if (receipt.ClaimCode is { } claim)
        {
            var image = QRCoder.PngByteQRCodeHelper.GetQRCode(claim, QRCoder.QRCodeGenerator.ECCLevel.M, 6);
            _receiptPanel.Children.Add(Text("顾客在「我的订单」扫码认领，有效期 30 天"));
            _receiptPanel.Children.Add(new Image { Source = ImageSource.FromStream(() => new MemoryStream(image)),
                WidthRequest = 164, HeightRequest = 164, HorizontalOptions = LayoutOptions.Start });
        }
        if (receipt.MemberCode is not null)
            _receiptPanel.Children.Add(Text($"会员 {receipt.MemberCode} · 本单积 {receipt.PointsEarned} · 抵扣积分 {receipt.PointsRedeemed} · 当前积分 {receipt.PointsBalance}", "PosReceiptPoints"));
    }

    private string ElectronicUrl(ApiReceipt receipt)=>_posService.ElectronicReceiptUrl(CurrentOperationsShop,receipt.ElectronicToken);

    private static Image ElectronicQr(string url)
    {
        var png=QRCoder.PngByteQRCodeHelper.GetQRCode(url,QRCoder.QRCodeGenerator.ECCLevel.M,6);
        return new Image { AutomationId="PosElectronicReceiptQr",Source=ImageSource.FromStream(()=>new MemoryStream(png)),
            WidthRequest=200,HeightRequest=200,HorizontalOptions=LayoutOptions.Start };
    }

    private void OpenElectronicReceipt(ApiReceipt receipt)=>
        ShowElectronicReceipt($"{receipt.ShopName} · {receipt.ReceiptNumber}",ElectronicUrl(receipt));

    private void ShowElectronicReceipt(string caption,string url)
    {
        CloseElectronicReceipt();
        var close=new Button { Text="关闭",AutomationId="PosCloseElectronicReceipt" };
        close.Clicked+=(_,_)=>CloseElectronicReceipt();
        var panel=new Border { Padding=24, Margin=20,HorizontalOptions=LayoutOptions.Center,VerticalOptions=LayoutOptions.Center,
            Content=new VerticalStackLayout {Spacing=12,Children={Heading("电子小票"),
                Text(caption),Text("顾客可用手机相机扫码查看小票与申请发票。"),
                ElectronicQr(url),close}} };
        panel.SetAppThemeColor(BackgroundColorProperty,Colors.White,Color.FromArgb("#26332B"));
        _electronicReceiptOverlay=new Grid {BackgroundColor=Color.FromArgb("#99000000"),ZIndex=110,Children={panel}};
        PageSurface.Children.Add(_electronicReceiptOverlay);
    }

    private void CloseElectronicReceipt()
    {
        if(_electronicReceiptOverlay is not { } overlay)return;
        PageSurface.Children.Remove(overlay);
        _electronicReceiptOverlay=null;
    }

    private async Task RefundAsync(CancellationToken ct)
    {
        RequireLossOnline();
        var receipt = _receipt ?? throw new FormatException("请先查询原单。");
        var line = _returnLine.SelectedItem as eShop.Shop.API.PosReceiptLine ?? throw new FormatException("请选择退货商品。");
        var quantity = Positive(_returnQuantity.Text, "退货数量");
        string reference = null;
        if (receipt.Reference is not null)
        {
            reference = await DisplayPromptAsync("手工扫码退款", "请先在商户应用原路退回，再填写退款参考号。", "登记退款", "取消", maxLength: 80);
            if (reference is null)
                return;
            if (string.IsNullOrWhiteSpace(reference))
                throw new FormatException("请填写退款参考号。");
        }
        var request = new PosRefundInput(RequireShift(), [new(line.DeliveryItemId, quantity)], "门店原单退货", reference);
        var key = OperationKey("refund", $"{receipt.OrderId}|{ShopRegistrationService.OperationFingerprint(request)}");
        var refund = await Post<PosRefundInput, PosRefundResult>($"/pos/sales/{receipt.OrderId}/returns", request, key.ToString("N"), ct);
        _pending.Remove("refund");
        await ReadReceiptAsync(ct);
        await RefreshStockPanelsAsync(ct);
        Message(WithLossWarnings($"退款已入账 · {Money(refund.Amount)}", refund.LossWarnings));
    }

    private async Task PrintAsync(CancellationToken ct)
    {
        var source = _receipt ?? throw new FormatException("请先查询或生成小票。");
        var memberCode = source.MemberCode is { } member ? "***" + member[^Math.Min(3, member.Length)..] : null;
        var receipt = new Receipt(source.ShopName, source.ReceiptNumber, source.Terminal,
            source.Cashier.ToString("N")[..8], source.CreatedOnUtc,
            source.Lines.Select(line => new eShop.ClientApp.Services.Pos.PosReceiptLine(
                line.ProductName, line.Quantity, line.UnitPrice, line.Amount, line.Discount)).ToArray(),
            source.Amount + source.Discount, source.Discount, source.Tax, source.Amount,
            [new(Enum.Parse<PosPaymentMethod>(source.Method), source.Amount, source.ChangeDue, source.Reference)],
            source.ChangeDue, memberCode, source.PointsEarned, source.PointsBalance, source.CouponCode, source.PointsRedeemed, source.ClaimCode,
            source.ElectronicToken is null?null:ElectronicUrl(source),source.ShopAddress,source.ShiftId,source.Received,source.RefundedAmount);
        try
        {
            var printer = Printer();
            await printer.PrintAsync(receipt, ct);
            Message(printer is FakeReceiptPrinter fake ? $"模拟小票已生成 · {fake.Prints[^1].Length} 字节" : "小票已发送到 Windows 打印队列。");
        }
        catch (Exception error) when (error is ArgumentException or Win32Exception or InvalidOperationException)
        {
            Message($"打印失败 · {error.Message}");
        }
    }

    private async Task SavePdfAsync(CancellationToken ct)
    {
        var source = _receipt ?? throw new FormatException("请先查询或生成小票。");
        using var content = new MemoryStream(await DownloadReceipt(source.OrderId, ct));
        var result = await CommunityToolkit.Maui.Storage.FileSaver.Default.SaveAsync(source.ReceiptNumber + ".pdf", content, ct);
        Message(result.IsSuccessful ? "小票 PDF 已保存。" : "小票 PDF 未保存。");
    }

    private async Task DrawerAsync(CancellationToken ct)
    {
        try
        {
            var printer = Printer();
            await printer.OpenDrawerAsync(CashDrawerReason.Test, ct);
            Message(printer is FakeReceiptPrinter ? "已记录模拟钱箱脉冲。" : "钱箱脉冲已发送。");
        }
        catch (Exception error) when (error is ArgumentException or Win32Exception or InvalidOperationException)
        {
            Message($"钱箱操作失败 · {error.Message}");
        }
    }

    private IReceiptPrinter Printer()
    {
        var real = _hardware.SelectedIndex == 1;
        var options = new PosHardwareOptions(real ? "WindowsSpooler" : "Fake", _printer.Text ?? "",
            _paper.SelectedIndex == 1 ? 58 : 80, real ? "PrinterPulse" : "Fake");
        options.Validate();
        if (_printerOptions != options)
        {
            _printerOptions = options;
            var renderer = new EscPosReceiptRenderer(options);
            _printerDevice = real ? new WindowsPosPrinter(options.PrinterName, renderer) : new FakeReceiptPrinter(renderer);
        }
        return _printerDevice;
    }

    private Guid OperationKey(string operation, string fingerprint)
    {
        if (_pending.TryGetValue(operation, out var prior) && prior.Fingerprint == fingerprint)
            return prior.Key;
        var key = Guid.NewGuid();
        _pending[operation] = (fingerprint, key);
        return key;
    }

    private long RequireShift() => _shift is { } shift && shift.TerminalId == SelectedTerminal?.Id
        ? shift.Id : throw new FormatException("请先在当前终端开班。");

    private static Entry Input(string id, bool numeric = false) => new() { AutomationId = id, Keyboard = numeric ? Keyboard.Numeric : Keyboard.Default };

    private new static VerticalStackLayout Field(string label, View input)
    {
        if (input.Parent is Layout previous)
            previous.Children.Remove(input);
        return ShopFinancePage.Field(label, input);
    }

    private static long Positive(string value, string field) =>
        long.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out var parsed) && parsed > 0
            ? parsed : throw new FormatException($"{field}必须为正整数。");

    private static decimal Amount(string value, string field, bool allowEmpty = false)
    {
        if (allowEmpty && string.IsNullOrWhiteSpace(value)) return 0;
        return decimal.TryParse(value, NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out var parsed) && parsed >= 0
            ? parsed : throw new FormatException($"{field}必须为非负金额。");
    }
}
