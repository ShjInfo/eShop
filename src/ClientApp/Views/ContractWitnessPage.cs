using eShop.Chat;
using eShop.ClientApp.Services.Identity;
using eShop.ClientApp.Services.Shops;

namespace eShop.ClientApp.Views;

internal sealed class ContractWitnessPage : ContentPage
{
    private readonly ContractWitnessView _witness;

    public ContractWitnessPage(ShopRegistrationService service, CustomerContext customers, CustomerContext.Scope scope, ContactEntry contact)
    {
        Title = "合约见证";
        var close = new Button { Text = "关闭" };
        close.Clicked += async (_, _) => await Navigation.PopModalAsync();
        _witness = new ContractWitnessView(service, customers, scope, contact, this, close);
        Content = _witness;
    }

    protected override void OnAppearing()
    {
        base.OnAppearing();
        _witness.Start();
    }

    protected override void OnDisappearing()
    {
        _witness.Stop();
        base.OnDisappearing();
    }
}

internal sealed class ContractWitnessView : ContentView
{
    private readonly ShopRegistrationService _service;
    private readonly CustomerContext _customers;
    private readonly CustomerContext.Scope _scope;
    private readonly ContactEntry _contact;
    private readonly Page _owner;
    private readonly CancellationTokenSource _lifetime = new();
    private readonly Label _status = new() {FontSize = 12};
    private readonly Label _selection = new() {FontSize = 13};
    private readonly VerticalStackLayout _list = new() {Spacing = 8};
    private readonly VerticalStackLayout _receipt = new() {Spacing = 8};
    private FileResult _contract;
    private readonly List<FileResult> _extras = [];
    private bool _busy, _started;

    public ContractWitnessView(ShopRegistrationService service, CustomerContext customers, CustomerContext.Scope scope,
        ContactEntry contact, Page owner, Button close = null)
    {
        _service = service;
        _customers = customers;
        _scope = scope;
        _contact = contact;
        _owner = owner;
        var heading = new Grid { ColumnDefinitions = [new(GridLength.Star), new(GridLength.Auto)] };
        heading.Add(new Label { Text = $"合约见证 · {contact.Name}", FontSize = 16, VerticalOptions = LayoutOptions.Center });
        if (close is not null) heading.Add(close, 1);
        Content = new ScrollView {Content = new VerticalStackLayout {Padding = 16, Spacing = 8, Children = {
            heading,
            new Label {Text = "请先与对方交换并阅读原文件。发起时只提交文件指纹，双方同意后平台才保存和读取正文及附件。这份托管记录不属于普通私聊的端到端加密范围。"},
            Action("选择合约正文", () => PickAsync(true)), Action("依次添加附件（最多四份）", () => PickAsync(false)),
            Action("清空已选文件", () => { _contract = null; _extras.Clear(); Selection(); return Task.CompletedTask; }),
            _selection, Action("发起并同意见证", StartWitnessAsync), _status,
            Action("刷新见证记录", LoadAsync), _list, _receipt
        }}};
    }

    internal void Start()
    {
        if (_started) return;
        _started = true;
        _customers.Changed += AccountChanged;
        _ = RunAsync(LoadAsync);
    }

    internal void Stop()
    {
        _customers.Changed -= AccountChanged;
        _lifetime.Cancel();
    }

    private void AccountChanged()
    {
        if (_customers.IsCurrent(_scope)) return;
        MainThread.BeginInvokeOnMainThread(() =>
        {
            _lifetime.Cancel();
            _contract = null;
            _extras.Clear();
            Selection();
            _list.Clear();
            _receipt.Clear();
            _status.Text = "账号已切换，请重新打开通讯录。";
        });
    }

    private CancellationToken Token()
    {
        if (!_customers.IsCurrent(_scope) || _lifetime.IsCancellationRequested) throw new OperationCanceledException();
        return _lifetime.Token;
    }

    private Button Action(string label,Func<Task> run)
    {
        var button = new Button {Text = label, FontSize = 13};
        button.Clicked += async (_, _) => await RunAsync(run);
        return button;
    }

    private async Task RunAsync(Func<Task> run)
    {
        if (_busy) return;
        _busy = true;
        _status.Text = "";
        try { Token(); await run(); }
        catch (OperationCanceledException) { }
        catch (Exception error) when (error is ArgumentException or HttpRequestException or IOException or InvalidOperationException or UnauthorizedAccessException)
        { if (!_lifetime.IsCancellationRequested) _status.Text = error.Message; }
        finally { _busy = false; }
    }

    private async Task PickAsync(bool main)
    {
        if (!main && _extras.Count >= 4) throw new InvalidOperationException("最多添加四份附件。");
        var picked = await FilePicker.Default.PickAsync(new PickOptions {PickerTitle = main ? "选择合约正文" : "选择附件"});
        Token();
        if (picked is null) return;
        if (main) _contract = picked;
        else _extras.Add(picked);
        Selection();
    }

    private void Selection() =>
        _selection.Text = (_contract is null ? "" : "正文 " + _contract.FileName + "\n") +
            string.Join("\n", _extras.Select(x => "附件 " + x.FileName));

    private async Task<WitnessFile[]> PrepareAsync()
    {
        if (_contract is null) throw new InvalidOperationException("请选择合约正文。");
        var files = new List<WitnessFile>();
        var buffer = new byte[32768];
        var total = 0;
        foreach (var selected in _extras.Prepend(_contract))
        {
            await using var input = await selected.OpenReadAsync();
            await using var file = new MemoryStream();
            int read;
            while ((read = await input.ReadAsync(buffer.AsMemory(), Token())) > 0)
            {
                total += read;
                if (total > WitnessDocument.MaxBytes) throw new InvalidOperationException("正文和附件合计不得超过 4 MB。");
                file.Write(buffer, 0, read);
            }
            files.Add(new(selected.FileName, file.ToArray()));
        }
        return files.ToArray();
    }

    private async Task StartWitnessAsync()
    {
        var digest = WitnessDocument.Digest(await PrepareAsync());
        if (!await _owner.DisplayAlertAsync("合约见证", "我已阅读以下文件，并同意对方确认后由平台保存。\n\n" + _selection.Text, "同意发起", "取消")) return;
        await _service.StartWitnessAsync(_contact.Id, new(digest), Token());
        await LoadAsync();
    }

    private async Task DecideAsync(WitnessCase row,string action)
    {
        WitnessFile[] files = null;
        if (action == "confirm")
        {
            files = await PrepareAsync();
            if (WitnessDocument.Digest(files) != row.Digest)
                throw new InvalidOperationException("文件内容、文件名或附件顺序和对方确认的版本不一致。");
            if (!await _owner.DisplayAlertAsync("合约见证", "我已阅读以下文件，并自愿同意由平台保存。\n\n" + _selection.Text, "同意保存", "取消")) return;
        }
        await _service.DecideWitnessAsync(_contact.Id, new(row.Id, action, files), Token());
        await LoadAsync();
    }

    private async Task LoadAsync()
    {
        var rows = await _service.WitnessCasesAsync(_contact.Id, Token());
        Token();
        _list.Clear();
        _receipt.Clear();
        if (rows.Length == 0) _list.Add(new Label {Text = "暂无见证记录。"});
        foreach (var row in rows)
        {
            var state = row.State switch {
                "Pending" => row.InitiatedByMe ? "待对方确认" : "待我确认", "Witnessed" => "已见证",
                "Declined" => "已拒绝", "Withdrawn" => "已撤回", _ => "已过期"
            };
            _list.Add(new Label {Text = $"{state} · {row.RequestedOnUtc.ToLocalTime():g}\n文件指纹 {row.Digest}", FontSize = 13});
            if (row.State == "Pending")
            {
                if (row.InitiatedByMe) _list.Add(Action("撤回", () => DecideAsync(row, "withdraw")));
                else
                {
                    _list.Add(Action("核对文件并同意见证", () => DecideAsync(row, "confirm")));
                    _list.Add(Action("拒绝", () => DecideAsync(row, "decline")));
                }
            }
            if (row.State == "Witnessed") _list.Add(Action("查看记录和文件", () => ReceiptAsync(row)));
        }
    }

    private async Task ReceiptAsync(WitnessCase row)
    {
        var receipt = await _service.WitnessReceiptAsync(_contact.Id, row.Id, Token());
        Token();
        _receipt.Clear();
        _receipt.Add(new Label {Text = $"见证编号 {receipt.Case.Id}\n文件指纹 {receipt.Case.Digest}\n" +
            $"发起确认 {receipt.Case.RequestedOnUtc.ToLocalTime():g} · 对方确认 {receipt.Case.CompletedOnUtc?.ToLocalTime():g}"});
        foreach (var file in receipt.Files)
            _receipt.Add(Action("导出 " + file.Name, async () =>
            {
                await using var stream = new MemoryStream(file.Content, writable: false);
                var saved = await CommunityToolkit.Maui.Storage.FileSaver.Default.SaveAsync(file.Name, stream, Token());
                if (!saved.IsSuccessful && saved.Exception is not OperationCanceledException)
                    _status.Text = "未能导出文件。";
            }));
    }
}
