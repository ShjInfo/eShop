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
        UpdateSettings.IsVisible = updates.IsSupported;
        InstalledVersion.Text = $"当前版本 {updates.CurrentVersion}";
    }

    private async void OnCheckUpdateClicked(object sender, EventArgs e)
    {
        await _updates.PresentAsync(this, manual: true);
    }
}
