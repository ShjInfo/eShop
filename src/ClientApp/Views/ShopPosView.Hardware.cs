using System.ComponentModel;
using System.Text.Json;
using eShop.ClientApp.Services.Pos;

namespace eShop.ClientApp.Views;

public sealed partial class ShopPosView
{
    private readonly Picker _installedPrinters=new() {AutomationId="PosInstalledPrinters",Title="Windows 打印机"};
    private readonly Picker _receiptEncoding=new() {AutomationId="PosReceiptEncoding",ItemsSource=new[]{"UTF-8","GB18030","GBK"},SelectedIndex=0};
    private readonly Label _printerState=BusinessPageTypography.Body("尚未检测打印机。","PosPrinterState");
    private readonly Entry _scannerTest=Input("PosScannerTest");
    private readonly Label _scannerState=BusinessPageTypography.Body("在下方输入框扫描商品条码，测试不会加购。","PosScannerState");
    private bool _hardwareEventsAttached;
    private string HardwarePreference=>IsMobilePos
        ?$"pos-hardware/{CurrentOperationsShop.Direct}/{CurrentOperationsShop.Id}/{_saleScope.Cashier:N}/{SelectedTerminal?.TerminalKey.ToString("N")??"unassigned"}"
        :$"pos-hardware/{CurrentOperationsShop.Direct}/{CurrentOperationsShop.Id}/{SelectedTerminal?.TerminalKey.ToString("N")??"unassigned"}";

    private View BuildHardwareWorkspace()
    {
        if(IsMobilePos)return BuildMobileHardwareWorkspace();
        if(!_hardwareEventsAttached)
        {
            _hardwareEventsAttached=true;
            _installedPrinters.SelectedIndexChanged+=(_,_)=>{if(_installedPrinters.SelectedItem is string name)_printer.Text=name;};
            _scannerTest.Completed+=(_,_)=>
            {
                try
                {
                    var value=PosBarcode.Normalize(_scannerTest.Text);
                    _scannerState.Text=$"接收成功 · {value.Length} 位 · 末尾 {value[^Math.Min(4,value.Length)..]} · 未加购";
                }
                catch(FormatException error){_scannerState.Text=error.Message;}
                _scannerTest.Text="";_scannerTest.Focus();
            };
        }
        LoadHardwareSettings();
        foreach(var view in new View[]{_printerState,_scannerState})DetachPosView(view);
        _scannerTest.Placeholder="点这里，用扫码枪扫描，结尾需带回车";
        var scanner=new VerticalStackLayout {Spacing=8,Children={
            BusinessPageTypography.Body("支持按键盘输入方式工作的扫码枪。USB 接收器或蓝牙需设为 HID 键盘模式，结束符设为回车（Enter）。"),
            BusinessPageTypography.Body("收银时点“扫码待命”，每扫一次加入一件；此处只检测输入，不查询商品、不付款。"),
            Field("扫码枪测试",_scannerTest),_scannerState}};
        var printing=new VerticalStackLayout {Spacing=8,Children={
            BusinessPageTypography.Body("Windows 模式仅向已安装的打印队列发送 ESC/POS 指令。请选支持该指令的热敏机，普通激光机和 PDF 打印机不适用。"),
            Pair(Field("输出方式",_hardware),Field("纸宽",_paper)),
            Action("刷新打印机列表","PosListPrinters",RefreshPrintersAsync),Field("已安装打印机",_installedPrinters),
            Field("打印队列名称（也可手填）",_printer),Field("中文编码（按打印机说明书选择）",_receiptEncoding),
            _printerState,Pair(Action("检测队列","PosProbePrinter",ProbePrinterAsync),Action("保存本机设置","PosSaveHardware",SaveHardwareSettingsAsync)),
            Action("预览小票版式","PosPreviewReceipt",PreviewReceiptAsync),Action("打印测试小票（非交易）","PosTestPrinter",PrintHardwareTestAsync),
            Pair(Action("打印当前小票","PosPrint",PrintAsync),WriteAction("测试钱箱","PosDrawer",DrawerAsync)),
            Action("保存小票 PDF","PosSavePdf",SavePdfAsync)}};
        return new VerticalStackLayout {Spacing=12,Children={PosSection("无线扫码枪",scanner),PosSection("热敏小票打印机",printing)}};
    }

    private PosHardwareOptions ReadHardwareOptions()
    {
        if(IsMobilePos)return ReadMobileHardwareOptions();
        var real=_hardware.SelectedIndex==1;
        var options=new PosHardwareOptions(real?"WindowsSpooler":"Fake",_printer.Text?.Trim()??"",
            _paper.SelectedIndex==1?58:80,real?"PrinterPulse":"Fake",_receiptEncoding.SelectedItem?.ToString()??"UTF-8");
        options.Validate();
        if(real&&string.IsNullOrWhiteSpace(options.PrinterName))throw new FormatException("请选择热敏打印机，或填写其 Windows 打印队列名称。");
        return options;
    }

    private PosReceiptPreviewView _receiptPreview;
    private bool _receiptPreviewWorkspaceEnabled;
    private Task PreviewReceiptAsync(CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        if(_receiptPreview is not null)return Task.CompletedTask;
        var receipt=_receipt is null?PosHardwareTestReceipt.DesignSample(CurrentOperationsShop.Name,SelectedTerminal?.Name??"示例终端",DateTimeOffset.Now):CurrentPrintReceipt();
        var preview=new PosReceiptPreviewView(receipt,_paper.SelectedIndex==1?58:80,_receiptEncoding.SelectedItem?.ToString()??"GBK"){ZIndex=95};
        preview.Closed+=(_,_)=>CloseReceiptPreview();
        _receiptPreview=preview;_receiptPreviewWorkspaceEnabled=SetWorkspaceEnabled(false);
        StopDirectScanner();PageSurface.Children.Add(preview);
        return Task.CompletedTask;
    }

    private void CloseReceiptPreview()
    {
        if(_receiptPreview is not {} preview)return;
        PageSurface.Children.Remove(preview);_receiptPreview=null;
        SetWorkspaceEnabled(_receiptPreviewWorkspaceEnabled);
        Dispatcher.Dispatch(StartDirectScanner);
    }

    private void LoadHardwareSettings()
    {
        if(IsMobilePos){LoadMobileHardwareSettings();return;}
        _installedPrinters.SelectedItem=null;
        _hardware.SelectedIndex=0;_paper.SelectedIndex=0;_printer.Text="";_receiptEncoding.SelectedIndex=0;
        _printerState.Text="尚未检测打印机。";
        try
        {
            var saved=Preferences.Default.Get(HardwarePreference,"");if(string.IsNullOrWhiteSpace(saved))return;
            var options=JsonSerializer.Deserialize<PosHardwareOptions>(saved);if(options is null)return;
            options.Validate();_hardware.SelectedIndex=options.Receipt==ReceiptAdapter.WindowsSpooler?1:0;
            _paper.SelectedIndex=options.PaperWidth==58?1:0;_printer.Text=options.PrinterName;
            _receiptEncoding.SelectedItem=options.EncodingName;
            _printerState.Text="已读取本机为本店终端保存的设置，尚未检测。";
        }
        catch(Exception error) when(error is JsonException or ArgumentException or NullReferenceException)
        {_printerState.Text="保存的设备设置无效，请重新选择并保存。";}
    }

    private Task SaveHardwareSettingsAsync(CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        var options=ReadHardwareOptions();
        try { Preferences.Default.Set(HardwarePreference,JsonSerializer.Serialize(options)); }
        catch(Exception error) when(error is IOException or UnauthorizedAccessException or System.Security.SecurityException)
        {
            _printerState.Text=IsMobilePos?"本机设置未保存，现有设置仍保留。请检查手机存储空间与应用状态后重试。":"本机设置未保存，现有设置仍保留。请从正常的 Windows 安装或构建目录重新打开程序后重试。";
            System.Diagnostics.Debug.WriteLine($"POS hardware preferences save failed: {error}");
            return Task.CompletedTask;
        }
        _printerState.Text=IsMobilePos?"已保存在本机，按本人、本店和当前终端区分。":"已保存在本机，按本店和当前终端区分；未上传设备设置。";return Task.CompletedTask;
    }

    private async Task RefreshPrintersAsync(CancellationToken ct)
    {
        if(!OperatingSystem.IsWindows()){_printerState.Text="本版本的打印机列表检测仅支持 Windows。";return;}
        try
        {
            var names=await Task.Run(WindowsPosPrinter.InstalledPrinters,ct);ct.ThrowIfCancellationRequested();
            var saved=_printer.Text;_installedPrinters.ItemsSource=names;
            _installedPrinters.SelectedItem=names.FirstOrDefault(x=>string.Equals(x,saved,StringComparison.OrdinalIgnoreCase));
            _printerState.Text=names.Length==0?"未发现 Windows 打印队列，请先安装打印机。":$"发现 {names.Length} 个打印队列；请按型号选择热敏机，不会自动选用普通打印机。";
        }
        catch(Exception error) when(error is Win32Exception or InvalidOperationException)
        {_printerState.Text=$"无法读取打印机列表 · {error.Message}；可填写已知的队列名称后检测。";}
    }

    private async Task ProbePrinterAsync(CancellationToken ct)
    {
        try
        {
            var options=ReadHardwareOptions();
            if(options.Receipt==ReceiptAdapter.Fake){_printerState.Text="当前为模拟输出，没有连接实体打印机。";return;}
            var status=await Task.Run(()=>WindowsPosPrinter.Probe(options.PrinterName),ct);ct.ThrowIfCancellationRequested();
            _printerState.Text=status==0?"Windows 队列可访问，无异常标记；是否出纸需打印测试确认。":$"Windows 队列可访问，状态码 0x{status:X}；请检查缺纸、脱机或暂停等状态。";
        }
        catch(Exception error) when(error is Win32Exception or ArgumentException or InvalidOperationException)
        {_printerState.Text=$"检测失败 · {error.Message}";}
    }

    private async Task PrintHardwareTestAsync(CancellationToken ct)
    {
        var options=ReadHardwareOptions();
        if(IsMobilePos&&options.Receipt==ReceiptAdapter.Fake){_printerState.Text="尚未连接打印机，请先配置蓝牙或 Wi-Fi。";return;}
        if(options.Receipt!=ReceiptAdapter.Fake&&
            !await DisplayAlertAsync("打印设备测试",$"打印机：{options.PrinterName}\n纸宽：{options.PaperWidth}mm\n编码：{options.EncodingName}\n\n发送一张“非交易”测试小票，不生成订单或收款。","打印测试","返回"))return;
        ct.ThrowIfCancellationRequested();
        var receipt=PosHardwareTestReceipt.Create(CurrentOperationsShop.Name,SelectedTerminal?.Name??"未选择终端",DateTimeOffset.Now);
        try
        {
            var printer=Printer();await printer.PrintAsync(receipt,ct);
            _printerState.Text=printer is FakeReceiptPrinter fake?$"模拟测试小票已生成 · {fake.Prints[^1].Length} 字节；未发送到实体打印机。":IsMobilePos?"测试小票数据已发送；请核对实际出纸、中文及纸宽。":"测试小票已提交 Windows 队列；请核对中文、纸宽、走纸和切纸。";
        }
        catch(Exception error) when(error is Win32Exception or ArgumentException or InvalidOperationException or IOException or TimeoutException or NotSupportedException or PermissionException)
        {_printerState.Text=$"测试出纸未确认 · {error.Message}；未生成交易，不会自动重打。";}
    }
}
