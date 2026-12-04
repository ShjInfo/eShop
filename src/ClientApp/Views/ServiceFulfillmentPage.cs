using System.Text.Json.Nodes;
using eShop.ClientApp.Services.Shops;
using eShop.StoreCommerce;

namespace eShop.ClientApp.Views;

public sealed class ServiceFulfillmentPage : ContentPage
{
    private readonly int shop;
    private readonly Guid order;
    private readonly bool worker;
    private readonly Func<CancellationToken, Task<ServiceFulfillmentOrder>> read;
    private readonly Func<string, JsonObject, CancellationToken, Task> send;
    private readonly Func<string, CancellationToken, Task<(string Name, byte[] Bytes)>> download;
    private readonly VerticalStackLayout details = new() { Spacing = 12 };
    private readonly Label status = BusinessPageTypography.Body("");
    private CancellationTokenSource scope = new();
    private bool busy;

    public ServiceFulfillmentPage(ShopRegistrationService shops, int shop, Guid order, bool worker = false)
        : this(shop, order, worker, ct => shops.GetServiceFulfillmentAsync(shop, order, worker, ct),
            shops.SendServiceFulfillmentAsync, shops.DownloadServiceFulfillmentAsync) { }

    internal ServiceFulfillmentPage(int shop, Guid order, bool worker,
        Func<CancellationToken, Task<ServiceFulfillmentOrder>> read,
        Func<string, JsonObject, CancellationToken, Task> send,
        Func<string, CancellationToken, Task<(string Name, byte[] Bytes)>> download)
    {
        this.shop = shop;
        this.order = order;
        this.worker = worker;
        this.read = read;
        this.send = send;
        this.download = download;
        Title = "订单履约";
        status.AutomationId = "fulfillment-status";
        var content = new VerticalStackLayout { Padding = 16, Spacing = 12, MaximumWidthRequest = 680 };
        content.Children.Add(new Label { Text = $"订单 {order:D} · {(worker ? "承办人" : "客户")}", FontSize = BusinessPageTypography.CaptionSize });
        content.Children.Add(status);
        content.Children.Add(details);
        content.Children.Add(Button("刷新本单进度", "fulfillment-refresh", () => RunAsync(RefreshAsync)));
        Content = new ScrollView { Content = content };
    }

    internal ServiceFulfillmentOrder? Current { get; private set; }
    internal bool Busy => busy;
    internal string? Failure { get; private set; }
    internal Func<FulfillmentAction, CancellationToken, Task<(string Name, byte[] Bytes)?>>? FixtureFilePicker { get; set; }
    internal Func<string, byte[], CancellationToken, Task>? FixtureFileSaver { get; set; }

    protected override async void OnAppearing()
    {
        base.OnAppearing();
        await RunAsync(RefreshAsync);
    }

    protected override void OnDisappearing()
    {
        scope.Cancel();
        scope.Dispose();
        scope = new();
        details.Children.Clear();
        Current = null;
        base.OnDisappearing();
    }

    private async Task RefreshAsync(CancellationToken ct)
    {
        var view = await read(ct);
        ct.ThrowIfCancellationRequested();
        Current = view;
        Title = view.Title;
        status.Text = view.Disputed ? "本单正在复核，暂停履约和结算。"
            : view.Paid <= 0 ? "待付款，付款到账后可办理。"
            : view.State == "Complete" ? "本单已结算。" : view.State == "Open" ? "本单履约中。" : "请核对本单结算进度。";
        details.Children.Clear();
        var steps = ServiceFulfillment.Steps(view, worker).ToArray();
        if (view.AuthorizationUntil is { } expiry)
        {
            details.Children.Add(BusinessPageTypography.Section("委托与材料"));
            details.Children.Add(BusinessPageTypography.Body($"授权期限至 {expiry.ToOffset(TimeSpan.FromHours(8)):yyyy-MM-dd HH:mm}（北京时间）"));
            if (view.MaterialKey is { } material) AddFile("下载已授权材料", "fulfillment-material", material, null);
            if (!worker)
            {
                if (view.ReceiptKey is { } receipt) AddFile("领取递交回执", "fulfillment-receipt", receipt, null);
                else details.Children.Add(BusinessPageTypography.Body("尚未收到递交回执，缺回执时无法结算。"));
            }
            foreach (var step in steps.Where(item => item.Action == FulfillmentAction.Material)) AddStep(view, step);
        }
        foreach (var line in view.Lines)
        {
            details.Children.Add(BusinessPageTypography.Body(line.Terms));
            details.Children.Add(new Label { FontSize = BusinessPageTypography.CaptionSize,
                Text = line.Accepted ? "已验收" : line.ProofKey.HasValue ? "待验收"
                    : line.Worked ? "作业已登记" : line.Confirmed ? "交接已确认" : "待交接" });
            if (line.Evidence is { } evidence) details.Children.Add(BusinessPageTypography.Body(evidence));
            if (line.PhotoKey is { } photo) AddFile("查看点位照片", $"fulfillment-photo-{line.LineKey:D}", photo, line.LineKey);
            foreach (var step in steps.Where(item => item.Line == line.LineKey)) AddStep(view, step);
        }
        foreach (var step in steps.Where(item => item.Action == FulfillmentAction.Settle)) AddStep(view, step);
    }

    private void AddStep(ServiceFulfillmentOrder view, FulfillmentStep step)
    {
        CheckBox? authorization = null;
        if (step.Action == FulfillmentAction.Material)
        {
            authorization = new() { AutomationId = "fulfillment-authorize", VerticalOptions = LayoutOptions.Center };
            var row = new Grid { ColumnDefinitions = [new(GridLength.Auto), new(GridLength.Star)] };
            var caption = BusinessPageTypography.Body("授权本单承办人在约定范围及期限内查看材料");
            row.Add(authorization);
            row.Add(caption, 1, 0);
            details.Children.Add(row);
        }
        Editor? report = null;
        if (step.NeedsReport)
        {
            report = new() { Placeholder = "填写履约结果", MaxLength = 500, AutomationId = $"fulfillment-report-{step.Line:D}" };
            details.Children.Add(report);
        }
        details.Children.Add(Button(step.Label, $"fulfillment-{step.Action}-{step.Line:D}", () => RunAsync(async ct =>
        {
            (string Name, byte[] Bytes)? file = null;
            if (step.FileTypes is not null)
            {
                if (step.Action == FulfillmentAction.Material && authorization?.IsChecked != true)
                    throw new InvalidOperationException("请先确认授权本单承办人查看材料。");
                file = FixtureFilePicker is {} choose ? await choose(step.Action, ct) : await PickFileAsync(step.Action, ct);
                if (file is null) return;
            }
            var command = ServiceFulfillment.Command(shop, view, worker, step.Action, step.Line, Guid.NewGuid(),
                report?.Text, file?.Bytes, file?.Name, authorization?.IsChecked == true);
            await send(command.Path, command.Payload, ct);
            await RefreshAsync(ct);
        })));
    }

    private void AddFile(string label, string automation, Guid key, Guid? line) =>
        details.Children.Add(Button(label, automation, () => RunAsync(async ct =>
        {
            var file = await download(ServiceFulfillment.FilePath(shop, order, worker, key, line), ct);
            ct.ThrowIfCancellationRequested();
            if (FixtureFileSaver is {} capture) await capture(file.Name, file.Bytes, ct);
            else
            {
                using var stream = new MemoryStream(file.Bytes, writable: false);
                var result = await CommunityToolkit.Maui.Storage.FileSaver.Default.SaveAsync(Path.GetFileName(file.Name), stream, ct);
                status.Text = result.IsSuccessful ? "本单凭据已保存。" : "未保存本单凭据。";
            }
        })));

    private async Task RunAsync(Func<CancellationToken, Task> action)
    {
        if (busy) return;
        busy = true;
        Failure = null;
        var ct = scope.Token;
        try { await action(ct); }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { }
        catch (Exception error) when (!ct.IsCancellationRequested)
        {
            Failure = error.Message;
            status.Text = error.Message;
        }
        finally { busy = false; }
    }

    private static Button Button(string label, string automation, Func<Task> action)
    {
        var button = new Button { Text = label, AutomationId = automation };
        button.Clicked += async (_, _) => await action();
        return button;
    }

    private static async Task<(string Name, byte[] Bytes)?> PickFileAsync(FulfillmentAction action, CancellationToken ct)
    {
        var limit = action == FulfillmentAction.Photo ? ServiceFulfillment.PhotoLimit : ServiceFulfillment.DocumentLimit;
        var file = await FilePicker.Default.PickAsync(new PickOptions
        {
            PickerTitle = action == FulfillmentAction.Photo ? "选择点位照片（JPEG 或 PNG）" : "选择 PDF 或 UTF-8 文本"
        });
        if (file is null) return null;
        ct.ThrowIfCancellationRequested();
        using var input = await file.OpenReadAsync();
        var bytes = new byte[limit + 1];
        var size = await input.ReadAtLeastAsync(bytes, bytes.Length, false, ct);
        if (size > limit) throw new InvalidOperationException("文件大小超出本单允许范围。");
        return (file.FileName, bytes[..size]);
    }
}
