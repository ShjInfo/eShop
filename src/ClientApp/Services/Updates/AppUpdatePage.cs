namespace eShop.ClientApp.Services.Updates;

internal sealed class AppUpdatePage : ContentPage
{
    private readonly AppUpdateService _updates;
    private readonly UpdateRelease _release;
    private readonly bool _forced;
    private readonly TaskCompletionSource _completion = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly Label _status = new() { LineBreakMode = LineBreakMode.WordWrap };
    private readonly ProgressBar _progress = new() { IsVisible = false };
    private readonly Button _install = new() { Text = "立即更新" };
    private readonly Button _later = new() { Text = "稍后" };
    private readonly Button _cancel = new() { Text = "取消下载", IsVisible = false };
    private readonly Button _settings = new() { Text = "打开安装权限设置", IsVisible = false };
    private CancellationTokenSource _download;
    private bool _closing;

    public AppUpdatePage(AppUpdateService updates, UpdateCheck check)
    {
        _updates = updates;
        _release = check.Release;
        _forced = check.Kind == UpdateKind.ForcedUpdate;
        Title = "应用更新";
        var content = new VerticalStackLayout
        {
            Padding = new Thickness(24, 32),
            Spacing = 14,
            MaximumWidthRequest = 520,
            HorizontalOptions = LayoutOptions.Fill,
            Children =
            {
                new Label { Text = $"更新到 {_release.Version}", FontSize = 26, FontAttributes = FontAttributes.Bold },
                new Label { Text = $"安装包大小 {_release.Size / (1024d * 1024):0.0} MB" },
                new Label { Text = _release.Notes, IsVisible = !string.IsNullOrWhiteSpace(_release.Notes) },
                _status, _progress, _install, _cancel, _settings, _later
            }
        };
        _later.IsVisible = !_forced;
        _status.Text = _forced ? "此版本需要更新后才能继续使用。" : "";
        _install.Clicked += async (_, _) => await DownloadAndInstallAsync();
        _cancel.Clicked += (_, _) => _download?.Cancel();
        _later.Clicked += async (_, _) => await CloseAsync();
#if ANDROID
        _settings.Clicked += (_, _) =>
        {
            try { AndroidUpdateInstaller.OpenInstallSettings(); }
            catch (Exception) { _status.Text = "无法打开系统设置，请在应用设置中允许安装未知应用。"; }
        };
#endif
        Content = new ScrollView { Content = content };
    }

    internal AppUpdatePage(string title, string message)
    {
        Title = title;
        var confirm = new Button { Text = "确定" };
        confirm.Clicked += async (_, _) => await CloseAsync();
        Content = new ScrollView
        {
            Content = new VerticalStackLayout
            {
                Padding = new Thickness(24, 32),
                Spacing = 14,
                MaximumWidthRequest = 520,
                HorizontalOptions = LayoutOptions.Fill,
                Children =
                {
                    new Label { Text = title, FontSize = 26, FontAttributes = FontAttributes.Bold },
                    new Label { Text = message, LineBreakMode = LineBreakMode.WordWrap },
                    confirm
                }
            }
        };
    }

    internal Task Completed => _completion.Task;

    protected override bool OnBackButtonPressed()
    {
        if (!_forced && _download is null)
            _ = CloseAsync();
        return true;
    }

    private async Task CloseAsync()
    {
        if (_forced || _closing || _download is not null) return;
        _closing = true;
        try
        {
            await Navigation.PopModalAsync();
            _completion.TrySetResult();
        }
        finally { _closing = false; }
    }

    private async Task DownloadAndInstallAsync()
    {
        if (_download is not null || _closing) return;
        using var download = new CancellationTokenSource();
        _download = download;
        _install.IsEnabled = false;
        _later.IsEnabled = false;
        _settings.IsVisible = false;
        _cancel.IsVisible = true;
        _progress.IsVisible = true;
        _progress.Progress = 0;
        _status.Text = "准备下载…";
        try
        {
            var progress = new Progress<double>(fraction =>
            {
                if (!ReferenceEquals(_download, download) || !_cancel.IsVisible) return;
                _progress.Progress = fraction;
                _status.Text = $"正在下载 {fraction:P0}";
            });
            var package = await _updates.DownloadAsync(_release, progress, download.Token);
            _cancel.IsVisible = false;
            _progress.Progress = 1;
            _status.Text = "已完成校验，正在打开安装程序…";
            await _updates.InstallAsync(package, _release);
            _status.Text = "请在系统安装界面确认安装。取消后可在这里重试。";
        }
#if ANDROID
        catch (AndroidInstallPermissionException ex)
        {
            _status.Text = ex.Message;
            _settings.IsVisible = true;
        }
#endif
        catch (Exception) when (download.IsCancellationRequested)
        {
            _status.Text = "下载已取消。";
        }
        catch (OperationCanceledException)
        {
            _status.Text = "下载超时，请重试。";
        }
        catch (Exception ex) when (ex is InvalidDataException or UpdateInstallException)
        {
            _status.Text = ex.Message;
        }
        catch (Exception)
        {
            _status.Text = "更新未完成，请检查网络、存储空间后重试。";
        }
        finally
        {
            _download = null;
            _cancel.IsVisible = false;
            _install.IsEnabled = true;
            _later.IsEnabled = true;
        }
    }
}
