using System.Globalization;
using CommunityToolkit.Maui.Storage;
using eShop.ClientApp.Services.Shops;

namespace eShop.ClientApp.Views;

public partial class DataExportView : ContentPage, IQueryAttributable
{
    protected override bool OnBackButtonPressed() => TaskPageNavigation.HandleSystemBack(this) || base.OnBackButtonPressed();
    private readonly ShopDataExportService _service;
    private int? _shopId;
    private CancellationTokenSource? _lifetime;
    private bool _busy;
    private bool _authorized;
    private DateTimeOffset? _quotaPausedUntil;

    public DataExportView(ShopDataExportService service)
    {
        _service = service;
        InitializeComponent();
        TaskPageNavigation.Attach(this);
        TypePicker.ItemsSource = new[] { "订单", "顾客" };
        TypePicker.SelectedIndex = 0;
    }

    public void ApplyQueryAttributes(IDictionary<string, object> query)
    {
        var shop = ShopContext.ReadShopId(query);
        if (_shopId != shop) _quotaPausedUntil = null;
        _shopId = shop;
        PageContextHeader.SetOperationsShop(this,shop);
        ShopName.Text = query.TryGetValue("shopName", out var name) ? name?.ToString() : $"店铺 #{_shopId}";
    }

    protected override async void OnAppearing()
    {
        base.OnAppearing();
        var lifetime = new CancellationTokenSource();
        _lifetime = lifetime;
        try
        {
            using var timer = new PeriodicTimer(TimeSpan.FromSeconds(3));
            await RunAsync(RefreshAsync);
            var ct = lifetime.Token;
            while (await timer.WaitForNextTickAsync(ct))
                if (!(_quotaPausedUntil > DateTimeOffset.UtcNow) &&
                    BindableLayout.GetItemsSource(Tasks) is ShopExportTask[] rows &&
                    rows.Any(row => row.Status is "queued" or "running"))
                    await RunAsync(RefreshAsync);
        }
        catch (OperationCanceledException) { }
        finally
        {
            if (ReferenceEquals(_lifetime, lifetime)) _lifetime = null;
            lifetime.Dispose();
        }
    }

    protected override void OnDisappearing()
    {
        _lifetime?.Cancel();
        _authorized = false;
        QuotaHint.Text = "";
        CreateButton.IsEnabled = false;
        BindableLayout.SetItemsSource(Tasks, null);
        base.OnDisappearing();
    }

    private async Task RunAsync(Func<int, CancellationToken, Task> action)
    {
        if (_busy || _shopId is not { } shopId || _lifetime is not { IsCancellationRequested: false } lifetime) return;
        _busy = true;
        CreateButton.IsEnabled = RefreshButton.IsEnabled = Tasks.IsEnabled = false;
        Status.Text = "";
        try { await action(shopId, lifetime.Token); }
        catch (OperationCanceledException) when (lifetime.IsCancellationRequested) { }
        catch (QuotaExceededException error)
        {
            _quotaPausedUntil = error.Reset;
            Status.Text = error.Message;
        }
        catch (InvalidOperationException error) { Status.Text = error.Message; }
        catch (Exception) { Status.Text = "导出请求未完成，请稍后重试。"; }
        finally
        {
            if (!lifetime.IsCancellationRequested && _shopId == shopId)
                QuotaHint.Text = _quotaPausedUntil > DateTimeOffset.UtcNow ? "" : await _service.QuotaLabelAsync(shopId);
            _busy = false;
            RefreshButton.IsEnabled = Tasks.IsEnabled = true;
            CreateButton.IsEnabled = _authorized;
        }
    }

    private async Task RefreshAsync(int shopId, CancellationToken ct)
    {
        _authorized = false;
        var rows = await _service.ListAsync(shopId, ct);
        ct.ThrowIfCancellationRequested();
        BindableLayout.SetItemsSource(Tasks, rows);
        _authorized = true;
    }

    private async void OnRefresh(object? sender, EventArgs e) => await RunAsync(RefreshAsync);

    private static bool ParseDate(string? text, out DateOnly? result)
    {
        result = null;
        if (string.IsNullOrWhiteSpace(text)) return true;
        if (!DateOnly.TryParseExact(text.Trim(), "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var date))
            return false;
        result = date;
        return true;
    }

    private async void OnCreate(object? sender, EventArgs e)
    {
        if (!ParseDate(FromDate.Text, out var from) || !ParseDate(ToDate.Text, out var to) || from > to)
        {
            Status.Text = "请输入有效的日期范围，格式为 yyyy-MM-dd。";
            return;
        }
        await RunAsync(async (shopId, ct) =>
        {
            await _service.CreateAsync(shopId, TypePicker.SelectedIndex == 1 ? "customers" : "orders", from, to, ct);
            await RefreshAsync(shopId, ct);
            Status.Text = "导出任务已创建。";
        });
    }

    private async void OnCopy(object? sender, EventArgs e)
    {
        if (sender is not Button { CommandParameter: ShopExportTask task }) return;
        await RunAsync(async (shopId, ct) =>
        {
            var path = await _service.LinkAsync(shopId, task.TaskId, ct);
            await Clipboard.Default.SetTextAsync(_service.AbsoluteLink(path));
            Status.Text = "链接已复制，下载时仍须以本店店主身份认证。";
        });
    }

    private async void OnDownload(object? sender, EventArgs e)
    {
        if (sender is not Button { CommandParameter: ShopExportTask task }) return;
        if (!await DisplayAlertAsync("下载店铺数据", "链接仅可使用一次，请准备好保存文件。", "继续", "取消")) return;
        await RunAsync(async (shopId, ct) =>
        {
            var path = await _service.LinkAsync(shopId, task.TaskId, ct);
            using var response = await _service.DownloadAsync(path, ct);
            await using var input = await response.Content.ReadAsStreamAsync(ct);
            var result = await FileSaver.Default.SaveAsync($"eshop-{task.Type}-{task.TaskId:N}.csv", input, ct);
            await RefreshAsync(shopId, ct);
            Status.Text = result.IsSuccessful ? "文件已保存。" : "文件未保存，下载链接已使用。";
        });
    }
}
