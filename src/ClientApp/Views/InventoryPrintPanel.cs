using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using eShop.ClientApp.Services.Identity;
using eShop.ClientApp.Services.Pos;
using eShop.ClientApp.Services.Shops;
using eShop.Shop.API;

namespace eShop.ClientApp.Views;

// In-page preview: closing never re-enters the purchasing page or clears its editor.
internal sealed partial class InventoryPrintPanel : ContentView
{
    public event EventHandler Closed;
    private readonly Func<CancellationToken, Task<InventoryPrintDocument>> _reload;
    private readonly CancellationToken _ct;
    private readonly IIdentityService _identity;
    private readonly string _subject;
    private readonly string _preference;
    private readonly InventoryPrintDocument _document;
    private readonly Picker _mode = new() { ItemsSource = new[] { "单据", "商品／批次标签" }, SelectedIndex = 0, AutomationId = "InventoryPrintMode" };
    private readonly Picker _labels = new() { Title = "选择商品／批次", AutomationId = "InventoryPrintLabel" };
    private readonly Picker _paper = new() { ItemsSource = new[] { "58 mm", "80 mm" }, SelectedIndex = 0, AutomationId = "InventoryPrintWidth" };
    private readonly Picker _encoding = new() { ItemsSource = new[] { "GBK", "GB18030", "UTF-8" }, SelectedIndex = 0, AutomationId = "InventoryPrintEncoding" };
    private readonly Picker _connection = new() { Title = "连接方式", AutomationId = "InventoryPrintConnection" };
    private readonly Entry _address = new() { Placeholder = "打印机 IP 地址", AutomationId = "InventoryPrintAddress" };
    private readonly Entry _port = new() { Text = "9100", Keyboard = Keyboard.Numeric, AutomationId = "InventoryPrintPort" };
    private readonly Entry _copies = new() { Text = "1", Keyboard = Keyboard.Numeric, AutomationId = "InventoryPrintCopies" };
    private readonly Picker _devices = new() { Title = "选择打印机", ItemDisplayBinding = new Binding(nameof(PrintDevice.Name)), AutomationId = "InventoryPrintDevice" };
    private readonly Label _state = new() { Text = "预览不会打印或改变库存。", FontSize = BusinessPageTypography.CaptionSize, AutomationId = "InventoryPrintState" };
    private readonly ContentView _preview = new();
    private readonly VerticalStackLayout _settings = new() { Spacing = 8, IsVisible = false };
    private readonly Button _print = new() { Text = "打印", FontSize = 14, AutomationId = "InventoryPrintSend" };
    private bool _busy;
    private sealed record PrintDevice(string Name, string Address);

    public InventoryPrintPanel(InventoryPrintDocument document, Func<CancellationToken, Task<InventoryPrintDocument>> reload,
        IIdentityService identity, string subject, string preference, PosHardwareOptions saved, CancellationToken ct)
    {
        _document = document; _reload = reload; _identity = identity; _subject = subject; _preference = preference; _ct = ct;
        BackgroundColor = Application.Current.RequestedTheme == AppTheme.Dark ? Color.FromArgb("#111827") : Color.FromArgb("#F4F6F4");
        var close = new Button { Text = "关闭", FontSize = 13, AutomationId = "InventoryPrintClose" };
        close.Clicked += (_, _) => { if (!_busy) Closed?.Invoke(this, EventArgs.Empty); };
        var header = new Grid { ColumnDefinitions = [new(GridLength.Star), new(GridLength.Auto)] };
        header.Add(BusinessPageTypography.Title("进销存打印")); header.Add(close, 1);
        _labels.ItemsSource = document.Labels.Select(x => x.Name + (x.BatchNo is null ? "" : " · " + x.BatchNo)).ToArray();
        if (document.Labels.Count > 0) _labels.SelectedIndex = 0;
        _connection.ItemsSource = OperatingSystem.IsWindows() ? new[] { "Windows 热敏打印队列", "Wi-Fi" } : new[] { "蓝牙", "Wi-Fi" };
        _connection.SelectedIndex = saved?.Receipt == ReceiptAdapter.Network ? 1 : 0;
        _paper.SelectedIndex = saved?.PaperWidth == 80 ? 1 : 0;
        if (saved is not null)
        {
            _encoding.SelectedItem = saved.EncodingName; _address.Text = saved.NetworkAddress; _port.Text = saved.NetworkPort.ToString(CultureInfo.InvariantCulture);
            if (saved.Receipt is ReceiptAdapter.Bluetooth or ReceiptAdapter.WindowsSpooler)
            { _devices.ItemsSource = new[] { new PrintDevice(saved.PrinterName, saved.BluetoothAddress ?? saved.PrinterName) }; _devices.SelectedIndex = 0; }
            _state.Text = "已读取本人、本店的打印配置；打印前仍需核对设备。";
        }
        var choose = new Button { Text = OperatingSystem.IsWindows() ? "读取打印队列" : "读取已配对打印机", FontSize = 14 };
        choose.Clicked += async (_, _) => await Run(async () =>
        {
            PrintDevice[] devices;
            if (OperatingSystem.IsWindows()) devices = WindowsPosPrinter.InstalledPrinters().Select(x => new PrintDevice(x, x)).ToArray();
            else
            {
#if ANDROID
                devices = (await AndroidPosBluetoothPrinter.PairedAsync()).Select(x => new PrintDevice(x.Name, x.Address)).ToArray();
#else
                throw new NotSupportedException("此平台不支持蓝牙小票打印。");
#endif
            }
            _ct.ThrowIfCancellationRequested(); _devices.ItemsSource = devices;
            _state.Text = devices.Length == 0 ? "未发现可用设备。" : "请选择实际使用的热敏打印机。";
        });
        var save = new Button { Text = "保存打印设置", FontSize = 14 };
        save.Clicked += async (_, _) => await Run(async () =>
        {
            await VerifyIdentity(); var options = ReadOptions(); Preferences.Default.Set(_preference, JsonSerializer.Serialize(options));
            _state.Text = "已保存本人、本店的进销存打印设置。";
        });
        _settings.Add(_connection); _settings.Add(_devices); _settings.Add(choose); _settings.Add(_address); _settings.Add(_port);
        _settings.Add(new Label { Text = "使用支持 ESC/POS 的热敏机；普通激光打印队列不能直接接收这些指令。", FontSize = BusinessPageTypography.CaptionSize });
        _settings.Add(_paper); _settings.Add(_encoding); _settings.Add(save);
        var settingsToggle = new Button { Text = "打印设备与纸宽 ▸", FontSize = 13 };
        settingsToggle.Clicked += (_, _) => { _settings.IsVisible = !_settings.IsVisible; };
        _print.Clicked += async (_, _) => await Run(PrintAsync);
        _mode.SelectedIndexChanged += (_, _) => Render(); _labels.SelectedIndexChanged += (_, _) => Render();
        _paper.SelectedIndexChanged += (_, _) => Render(); _encoding.SelectedIndexChanged += (_, _) => Render();
        _connection.SelectedIndexChanged += (_, _) => ConnectionChanged();
        var body = new VerticalStackLayout { Spacing = 8, Children = { _mode, _labels, new Label { Text = "份数（1—20，标签逐份走纸）", FontSize = BusinessPageTypography.CaptionSize }, _copies,
            settingsToggle, _settings, _state, BuildCodeCheck(), _preview } };
        var root = new Grid { Padding = 12, RowSpacing = 8, RowDefinitions = [new(GridLength.Auto), new(GridLength.Star), new(GridLength.Auto)] };
        root.Add(header); root.Add(new ScrollView { Content = body }, 0, 1); root.Add(_print, 0, 2); Content = root;
        ConnectionChanged(); Render();
    }
    internal static string Preference(bool direct, int shop, string subject) => $"inventory-printer/{direct}/{shop}/" + Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(subject)));
    private void ConnectionChanged()
    {
        _address.IsVisible = _port.IsVisible = _connection.SelectedIndex == 1;
        _devices.IsVisible = _connection.SelectedIndex == 0;
    }
    private string LabelKey => _mode.SelectedIndex == 1 && _labels.SelectedIndex >= 0 ? _document.Labels[_labels.SelectedIndex].Key : null;
    private void Render()
    {
        _labels.IsVisible = _mode.SelectedIndex == 1;
        if (_mode.SelectedIndex == 1 && LabelKey is null) { _preview.Content = BusinessPageTypography.Body("本单没有可打印的商品标签。"); return; }
        _preview.Content = PosReceiptPreviewView.CreatePaper(InventoryPrintLayout.Create(_document, new("Fake", "", _paper.SelectedIndex == 0 ? 58 : 80, "Fake", _encoding.SelectedItem?.ToString() ?? "GBK"), LabelKey));
    }
    private PosHardwareOptions ReadOptions()
    {
        var network = _connection.SelectedIndex == 1; var device = _devices.SelectedItem as PrintDevice;
        if (!network && device is null) throw new FormatException("请在打印设备中选择实际使用的热敏打印机。");
        if (!int.TryParse(_port.Text, out var port)) throw new FormatException("打印端口无效。");
        var options = new PosHardwareOptions(network ? "Network" : OperatingSystem.IsWindows() ? "WindowsSpooler" : "Bluetooth",
            network ? "Wi-Fi热敏机" : device!.Name, _paper.SelectedIndex == 0 ? 58 : 80, "Fake", _encoding.SelectedItem?.ToString() ?? "GBK", _address.Text, port, network ? null : device?.Address);
        options.Validate(); return options;
    }
    private async Task VerifyIdentity()
    {
        var user = await _identity.GetUserInfoAsync(); _ct.ThrowIfCancellationRequested();
        if (user.IsGuestIdentity || user.UserId != _subject) throw new InvalidOperationException("账号已变化，请重新打开打印页面。");
    }
    private async Task PrintAsync()
    {
        await VerifyIdentity();
        if (!int.TryParse(_copies.Text, out var copies) || copies is < 1 or > 20) throw new FormatException("打印份数应为1至20。");
        var label = LabelKey;
        if (_mode.SelectedIndex == 1 && label is null) throw new FormatException("请先选择标签。");
        var options = ReadOptions(); var document = await _reload(_ct); _ct.ThrowIfCancellationRequested();
        if (document.ShopId != _document.ShopId || document.Kind != _document.Kind || document.Id != _document.Id)
            throw new InvalidOperationException("当前店铺或单据已变化，请重新打开打印。");
        var layout = InventoryPrintLayout.Create(document, options, label);
        var page = Window?.Page ?? Application.Current.Windows.First().Page;
        if (!await page.DisplayAlertAsync("确认打印", $"{document.Title} {document.Number}\n{(label is null ? document.Status : "商品／批次标签")}\n{options.PrinterName} · {options.PaperWidth}mm · {copies}份\n打印不会过账或收款。", "打印", "返回")) return;
        _ct.ThrowIfCancellationRequested(); await VerifyIdentity();
        var renderer = new EscPosReceiptRenderer(options); var bytes = renderer.Render(layout);
        IRawDocumentPrinter printer = options.Receipt switch
        {
            ReceiptAdapter.WindowsSpooler => new WindowsPosPrinter(options.PrinterName, renderer),
            ReceiptAdapter.Network => new TcpPosPrinter(options, renderer),
#if ANDROID
            ReceiptAdapter.Bluetooth => new AndroidPosBluetoothPrinter(options, renderer),
#endif
            _ => throw new NotSupportedException("当前连接方式不可用。")
        };
        var sent = 0;
        try { for (; sent < copies; sent++) await printer.PrintRawAsync(bytes, _ct); }
        catch { _state.Text = $"已完成发送 {sent}/{copies} 份；后续发送中断，可能已有部分出纸，不会自动重打。请先核对实物。"; throw; }
        _state.Text = $"{(label is null ? document.Title + " " + document.Number : "标签 · " + document.Labels.Single(x=>x.Key==label).Name)}：已发送 {sent} 份，请核对实际出纸；库存与单据状态未因打印改变。";
    }
    private async Task Run(Func<Task> action)
    {
        if (_busy || _ct.IsCancellationRequested) return;
        _busy = true; _print.IsEnabled = false;
        try { await action(); }
        catch (OperationCanceledException) { }
        catch (Exception e) { _state.Text += "\n" + e.Message; }
        finally { _busy = false; _print.IsEnabled = true; }
    }
}
