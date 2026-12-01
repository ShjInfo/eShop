namespace eShop.ClientApp.Views;

public partial class CustomerHeaderView : ContentView
{
    public CustomerHeaderView()
    {
        InitializeComponent();
        Loaded+=async(_,_)=>{eShop.ClientApp.Services.Shops.FestivalThemeState.Changed-=FestivalChanged;eShop.ClientApp.Services.Shops.FestivalThemeState.Changed+=FestivalChanged;PaintFestival();
            try{var service=Handler?.MauiContext?.Services.GetService<eShop.ClientApp.Services.Shops.ShopRegistrationService>();if(service is not null)await service.GetPlatformFestivalAsync(CancellationToken.None);}catch(Exception){} };
        Unloaded+=(_,_)=>eShop.ClientApp.Services.Shops.FestivalThemeState.Changed-=FestivalChanged;
        BindingContextChanged+=(_,_)=>PaintFestival();
    }
    private void FestivalChanged(object sender,EventArgs e)=>Dispatcher.Dispatch(PaintFestival);
    private void PaintFestival()
    {
        if(FestivalMark is null)return;
        var festival=eShop.ClientApp.Services.Shops.FestivalThemeState.Current?.Festival;
        FestivalMark.Text=festival?.ChangePlatformMark==true?eShop.Festivals.PlatformFestivalRules.Glyph(festival.Icon):"";
    }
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
