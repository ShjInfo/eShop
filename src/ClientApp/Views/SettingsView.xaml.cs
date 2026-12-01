using eShop.ClientApp.Services.Updates;

namespace eShop.ClientApp.Views;

public partial class SettingsView : ContentPageBase
{
    private readonly AppUpdateService _updates;

    public SettingsView(SettingsViewModel viewModel, AppUpdateService updates)
    {
        _updates = updates;
        BindingContext = viewModel;
        InitializeComponent();
        TaskPageNavigation.Attach(this, title:"设置");
        UpdateSettings.IsVisible = updates.IsSupported;
        InstalledVersion.Text = $"当前版本 {updates.CurrentVersion}";
    }

    private async void OnPrivacyPolicyClicked(object sender, EventArgs e)
    {
        try
        {
            if (await Browser.Default.OpenAsync(new Uri("https://jieshanghui.cn/privacy/"), BrowserLaunchMode.External))
                return;
        }
        catch (Exception)
        {
            // Show the same message if the platform cannot launch a browser.
        }
        await DisplayAlertAsync("隐私政策", "暂时无法打开浏览器，请稍后重试。", "确定");
    }

    private async void OnCheckUpdateClicked(object sender, EventArgs e)
    {
        await _updates.PresentAsync(this, manual: true);
    }
}
