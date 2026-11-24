namespace eShop.ClientApp.Views;

public partial class CustomerHeaderView : ContentView
{
    public CustomerHeaderView() => InitializeComponent();
    private async void OnMessagePreviewClicked(object sender,EventArgs e)=>await MessagePreviewPage.ShowAsync();

    public async Task AnimateBasketAsync()
    {
        await badge.ScaleToAsync(1.2);
        await badge.ScaleToAsync(1.0);
    }

    public async Task AnimateNotificationsAsync()
    {
        await notificationBadge.ScaleToAsync(1.2);
        await notificationBadge.ScaleToAsync(1.0);
    }
}
