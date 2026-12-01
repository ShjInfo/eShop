using eShop.Shop.API;

namespace eShop.ClientApp.Views;

internal sealed partial class InventoryPrintPanel
{
    private readonly Entry _checkCode = new() { Placeholder = "扫描已打印的单据或商品标签", MaxLength = 256, ReturnType = ReturnType.Done, FontSize = 13, AutomationId = "InventoryVerifyCode" };
    private readonly Label _checkResult = new() { FontSize = 14, AutomationId = "InventoryVerifyResult" };
    private BarcodeScannerView _codeScanner;
    private int _checkVersion;

    private View BuildCodeCheck()
    {
        var fields = new VerticalStackLayout { Spacing = 6, IsVisible = false };
        var toggle = new Button { Text = "扫码核对", FontSize = 13, AutomationId = "InventoryVerifyToggle" };
        toggle.Clicked += (_, _) => { fields.IsVisible = !fields.IsVisible; };
        var check = new Button { Text = "核对识别码", FontSize = 13, AutomationId = "InventoryVerifySubmit" };
        check.Clicked += async (_, _) => await Run(() => VerifyCodeAsync(_checkCode.Text, "扫码枪／输入核对"));
        _checkCode.Completed += async (_, _) => await Run(() => VerifyCodeAsync(_checkCode.Text, "扫码枪／输入核对"));
        fields.Add(new Label { Text = "仅核对本单商品或批次，不办理出入库、不加入收银清单。扫码枪可在输入框中扫描后回车。", FontSize = 12 });
        fields.Add(_checkCode); fields.Add(check);
        if (OperatingSystem.IsAndroid() || OperatingSystem.IsIOS())
        {
            var camera = new Button { Text = "相机扫码核对", FontSize = 13, AutomationId = "InventoryVerifyCamera" };
            camera.Clicked += async (_, _) => await Run(() => OpenCodeScannerAsync(true)); fields.Add(camera);
            var photo = new Button { Text = "照片核对", FontSize = 13, AutomationId = "InventoryVerifyPhoto" };
            photo.Clicked += async (_, _) =>
            {
                if (_busy) return;
                await Run(() => OpenCodeScannerAsync(false));
                // Release the action guard before the picker returns a barcode to its own verification action.
                if (_codeScanner?.IsVisible == true) await _codeScanner.PickImageAsync();
            };
            fields.Add(photo);
        }
        fields.Add(_checkResult);
        Unloaded += (_, _) => { ++_checkVersion; _codeScanner?.Close(); };
        return new VerticalStackLayout { Spacing = 6, Children = { toggle, fields } };
    }

    private async Task OpenCodeScannerAsync(bool useCamera)
    {
        await VerifyIdentity();
        if (useCamera)
        {
            var granted = await Permissions.CheckStatusAsync<Permissions.Camera>();
            if (granted != PermissionStatus.Granted) granted = await Permissions.RequestAsync<Permissions.Camera>();
            if (granted != PermissionStatus.Granted) { _checkResult.Text = "相机权限未授予，可使用照片或扫码枪输入核对。"; return; }
        }
        _ct.ThrowIfCancellationRequested();
        if (Content is not Grid surface) return;
        if (_codeScanner is null)
        {
            _codeScanner = new BarcodeScannerView { IsVisible = false, ZIndex = 200, AutomationId = "InventoryVerifyScanner" };
            _codeScanner.BarcodeDetected += async code =>
            {
                if (_ct.IsCancellationRequested || !IsLoaded) return;
                _checkCode.Text = code;
                await Run(() => VerifyCodeAsync(code, _codeScanner.LastDetectionFromImage ? "相册实物照片识读" : "相机识读"));
            };
            _codeScanner.CameraError += _ => { _codeScanner.Close(); _checkResult.Text = "相机识读失败，请重新对准标签或从相册选择实物照片。"; };
            _codeScanner.ImageBarcodeNotFound += () => { _codeScanner.Close(); _checkResult.Text = "照片中未识别到二维码，请拍清完整码面和四周留白。"; };
            Grid.SetRowSpan(_codeScanner, surface.RowDefinitions.Count); surface.Add(_codeScanner);
        }
        _checkResult.Text = useCamera ? "请将已打印标签的完整二维码对准相机。" : "请选择只包含本张实物标签二维码的照片。";
        _codeScanner.Open(useCamera);
    }

    private async Task VerifyCodeAsync(string value, string source)
    {
        var version = ++_checkVersion;
        _checkResult.Text = "正在核对识别码与本店原单…";
        try
        {
            await VerifyIdentity();
            var document = await _reload(_ct); _ct.ThrowIfCancellationRequested();
            if (document.ShopId != _document.ShopId || document.Kind != _document.Kind || document.Id != _document.Id)
                throw new InvalidOperationException("店铺或单据已变化，请重新打开扫码核对。");
            var label = document.MatchCode(value);
            await VerifyIdentity();
            if (version != _checkVersion || !IsLoaded) return;
            var description = label is null ? $"{document.Title} {document.Number} · {document.Status}"
                : $"{label.Name} · 商品 #{label.ProductId}" + (label.ReceiptLine is null ? "" : $"\n批次 {label.BatchNo ?? "未填写"} · 生产 {label.ProductionDate:yyyy-MM-dd} · 到期 {label.ExpiryDate:yyyy-MM-dd}");
            _checkResult.Text = $"核对通过 · {source}\n{document.ShopName} · {document.Number}\n{description}\n{value}\n仅识别核对，库存与账务未改变。";
        }
        catch (OperationCanceledException) { }
        catch (Exception error)
        {
            if (version == _checkVersion && IsLoaded && !_ct.IsCancellationRequested)
                _checkResult.Text = $"核对未通过 · {source}\n{error.Message}\n未改变库存或账务。";
        }
    }
}
