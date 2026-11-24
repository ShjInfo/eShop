namespace eShop.ClientApp.Views;

public partial class CatalogItemView
{
    private async void OnPreviewMessagesClicked(object sender,EventArgs e)
    {
        if(BindingContext is CatalogItemViewModel {CanOpenPrivateMessages:true})await MessagePreviewPage.ShowAsync();
    }
    private async void OnPreviewShopCartClicked(object sender,EventArgs e)
    {
        if(BindingContext is CatalogItemViewModel {CanEditShopCart:true})await BasketPreviewPage.ShowAsync();
    }
    private readonly CatalogItemViewModel _viewModel;
    private IDispatcherTimer _promotionTimer;
    public CatalogItemView(CatalogItemViewModel viewModel)
    {
        _viewModel = viewModel;
        BindingContext = viewModel;
        InitializeComponent();
#if DEBUG && WINDOWS
        if (Development.DetailScopeAcceptance.Enabled)
        {
            DetailLayout.RowDefinitions.Insert(1, new RowDefinition(GridLength.Auto));
            Grid.SetRow(DetailsScroll, 2);
            var controls = new Development.DetailScopeAcceptanceControls(viewModel);
            DetailLayout.Add(controls, 0, 1);
        }
#endif
    }

    protected override void OnAppearing()
    {
        _viewModel.ActivateDetails();
        base.OnAppearing();
        Services.Theme.CurrencyDisplayState.Current.PropertyChanged += CurrencyChanged;
        _viewModel.CatalogItem?.RefreshPromotion(DateTimeOffset.UtcNow);
        _promotionTimer ??= Dispatcher.CreateTimer();
        _promotionTimer.Interval = TimeSpan.FromSeconds(1);
        _promotionTimer.Tick -= RefreshCountdown;
        _promotionTimer.Tick += RefreshCountdown;
        _promotionTimer.Start();
    }
    protected override void OnDisappearing()
    {
        _promotionTimer?.Stop();
        Services.Theme.CurrencyDisplayState.Current.PropertyChanged -= CurrencyChanged;
        _viewModel.DeactivateDetails();
        base.OnDisappearing();
    }
    private void RefreshCountdown(object sender, EventArgs args) => _viewModel.CatalogItem?.RefreshCountdown(DateTimeOffset.UtcNow);
    private void CurrencyChanged(object sender, System.ComponentModel.PropertyChangedEventArgs args)
        => _viewModel.RefreshPromotionDetails();

    private void OnDetailsSizeChanged(object sender, EventArgs e)
    {
        if (ProductPicture is null || DetailsScroll.Width <= 0 || DetailsScroll.Height <= 0)
            return;

        // Match the content grid's 16-DIP padding on both sides.
        var contentWidth = Math.Max(1, DetailsScroll.Width - 32);
        var pictureSize = Math.Min(contentWidth, Math.Clamp(DetailsScroll.Height * 0.6, 120, 500));
        ProductPicture.WidthRequest = pictureSize;
        ProductPicture.HeightRequest = pictureSize;
    }
}
