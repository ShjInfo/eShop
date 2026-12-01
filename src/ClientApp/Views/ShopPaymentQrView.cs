using eShop.ClientApp.Services.Shops;
using eShop.ClientApp.ViewModels;
using eShop.Shop.API;

namespace eShop.ClientApp.Views;

public sealed class ShopPaymentQrView(ShopRegistrationService service, IShopService direct)
    : ShopFinancePage(service, direct, "shop-payment-qrs", "商户收款码", paginated: false)
{
    private static readonly string[] Providers = ["WeChat", "Alipay", "Bank", "Other"];
    private readonly ShopPaymentQrViewModel _form = new();

    protected override void ResetShop() => _form.Select(null);

    protected override async Task LoadPageAsync(int page, CancellationToken ct)
    {
        if (Role != "Owner" || FeatureVersion < 19)
        {
            Message("仅店主可管理商户收款码。");
            return;
        }

        var accounts = (await Get<ShopFundAccount[]>("/funds/accounts", ct)).Where(row => row.Kind == 1 && row.IsActive).ToArray();
        var qrs = await Get<PosQr[]>("/pos/payment-qrs", ct);
        ct.ThrowIfCancellationRequested();
        var target=CurrentOperationsShop;
        Rows.Children.Add(Action("本店平台付款入口码","ShopPaymentEntry",_=>Navigation.PushModalAsync(new ShopPaymentEntryPage(target.Id,target.Name))));
        Rows.Children.Add(Heading("本店收款码"));
        foreach (var qr in qrs)
        {
            Rows.Children.Add(Text($"{qr.Name} · {qr.MerchantName} · 尾号 {qr.AccountMask} · {qr.Provider} · "
                + $"{(qr.IsDefault ? "默认 · " : "")}{(qr.IsActive ? "启用" : "停用")} · {qr.UpdatedOnUtc.ToLocalTime():yyyy-MM-dd HH:mm}"));
            Rows.Children.Add(Action("查看 / 编辑", $"QrEdit{qr.Id}", token => EditAsync(qr, accounts, token)));
        }
        Rows.Children.Add(Action("新增收款码", "QrCreate", token => EditAsync(null, accounts, token)));
        if (qrs.Length == 0)
            await EditAsync(null, accounts, ct);
    }

    private async Task EditAsync(PosQr qr, ShopFundAccount[] accounts, CancellationToken ct)
    {
        _form.Select(qr);
        Editor.Children.Clear();
        var name = new Entry { Text = qr?.Name, MaxLength = 80, AutomationId = "QrName" };
        var merchant = new Entry { Text = qr?.MerchantName, MaxLength = 120, AutomationId = "QrMerchant" };
        var mask = new Entry { Text = qr?.AccountMask, MaxLength = 4, Keyboard = Keyboard.Numeric, AutomationId = "QrMask" };
        var provider = new Picker { ItemsSource = Providers, SelectedIndex = qr is null ? 0 : Array.IndexOf(Providers, qr.Provider), AutomationId = "QrProvider" };
        var bank = new Picker { ItemsSource = accounts, ItemDisplayBinding = new Binding(nameof(ShopFundAccount.Name)), AutomationId = "QrBank" };
        bank.SelectedItem = accounts.FirstOrDefault(row => row.Id == qr?.FundAccountId) ?? (qr is null ? accounts.FirstOrDefault() : null);
        var setDefault = new Switch { IsToggled = qr?.IsDefault ?? false, AutomationId = "QrDefault" };
        var preview = new Image { WidthRequest = 170, HeightRequest = 170, HorizontalOptions = LayoutOptions.Start, AutomationId = "QrPreview" };
        if (qr is not null)
        {
            var bytes = await DownloadPosQr(qr.Id, ct);
            preview.Source = ImageSource.FromStream(() => new MemoryStream(bytes, writable: false));
        }
        Editor.Children.Add(Heading(qr is null ? "新增商户收款码" : "编辑商户收款码"));
        Editor.Children.Add(Text("仅上传本店商户收款码。款项由商户账户直接收取，平台不代收。"));
        Editor.Children.Add(Pair(Field("名称", name), Field("渠道", provider)));
        Editor.Children.Add(Pair(Field("商户名称", merchant), Field("账户末四位", mask)));
        Editor.Children.Add(Pair(Field("本店银行账户", bank), Field("设为默认", setDefault)));
        Editor.Children.Add(preview);
        if (!CanWrite)
            return;
        if (accounts.Length == 0)
            Editor.Children.Add(Text("请在资金流页面先启用本店银行账户。"));
        Editor.Children.Add(Action("选择 PNG / JPEG", "QrUpload", async token =>
        {
            var file = await FilePicker.Default.PickAsync(new PickOptions { PickerTitle = "选择商户收款码", FileTypes = FilePickerFileType.Images });
            if (file is null)
                return;
            await using var stream = await file.OpenReadAsync();
            await _form.LoadImageAsync(stream, token);
            var bytes = _form.Image;
            preview.Source = ImageSource.FromStream(() => new MemoryStream(bytes, writable: false));
        }));
        Editor.Children.Add(Action("保存", "QrSave", async token =>
        {
            var request = _form.Request(name.Text ?? "", (string)provider.SelectedItem, merchant.Text ?? "", mask.Text ?? "",
                (bank.SelectedItem as ShopFundAccount)?.Id ?? 0, setDefault.IsToggled);
            if (qr is null)
                await Post<PosQrWrite, PosQr>("/pos/payment-qrs", request, request.QrKey.ToString("N"), token);
            else
                await Put<PosQrWrite, PosQr>($"/pos/payment-qrs/{qr.Id}", request, token);
            await RefreshAsync(token);
            Message("商户收款码已保存。");
        }));
        if (qr is not null)
            Editor.Children.Add(Action(qr.IsActive ? "停用" : "启用", "QrToggle", async token =>
            {
                await Post<PosQrState, PosQr>($"/pos/payment-qrs/{qr.Id}/active", new(qr.RowVersion, !qr.IsActive), null, token);
                await RefreshAsync(token);
                Message(qr.IsActive ? "商户收款码已停用。" : "商户收款码已启用。");
            }));
    }
}
