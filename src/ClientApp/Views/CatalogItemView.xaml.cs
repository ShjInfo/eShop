namespace eShop.ClientApp.Views;

public partial class CatalogItemView
{
    private bool _openingProductChat;
    private async void OnChatWithOwnerClicked(object sender,EventArgs args)
    {
        if (_openingProductChat || _viewModel.DetailShopId is not { } shop || _viewModel.CatalogItem is not { } product) return;
        var services=Handler?.MauiContext?.Services;
        var service=services?.GetService<Services.Shops.ShopRegistrationService>();
        var customers=services?.GetService<Services.Identity.CustomerContext>();
        var scope=customers?.Current.Scope;
        if(scope?.IsAuthenticated!=true){await DisplayAlertAsync("和店主聊聊","请先登录，再给店主留言。","确定");return;}
        if(service is null)return;
        _openingProductChat=true;
        try{await Navigation.PushModalAsync(new ProductOwnerChatPage(service,customers,scope,shop,product.Id,product.Name));}
        finally{_openingProductChat=false;}
    }
    private async void OnDetailShopInfoClicked(object sender,EventArgs e)
    {
        if(_viewModel.DetailShopId is not {} id)return;
        var service=Handler?.MauiContext?.Services.GetService<Services.Shops.IShopWorkspaceService>();
        if(service is null)return;
        try
        {
            var shop=await service.GetPublicStoreDirectoryEntryAsync(id,CancellationToken.None);
            if(shop is null){await DisplayAlertAsync("店铺信息","本店公开资料暂不可访问。","关闭");return;}
            var text=string.Join("\n",new[]{shop.Name,shop.CategoryName,shop.Address,shop.Phone,shop.Introduction}.Where(value=>!string.IsNullOrWhiteSpace(value)));
            await DisplayAlertAsync("店铺信息",text,"关闭");
        }
        catch(Exception error)when(error is HttpRequestException or InvalidOperationException or System.Text.Json.JsonException or TaskCanceledException)
        {await DisplayAlertAsync("店铺信息","店铺资料暂时无法读取，请稍后重试。","关闭");}
    }
    protected override bool OnBackButtonPressed()
    {
        _ = _viewModel.DismissCommand.ExecuteAsync(null);
        return true;
    }
    private readonly CatalogItemViewModel _viewModel;
    private IDispatcherTimer _promotionTimer;
    public CatalogItemView(CatalogItemViewModel viewModel)
    {
        _viewModel = viewModel;
        BindingContext = viewModel;
        InitializeComponent();
#if ANDROID
        SafeAreaEdges = new Microsoft.Maui.SafeAreaEdges(Microsoft.Maui.SafeAreaRegions.Container);
#endif
#if DEBUG && WINDOWS
        if (Development.DetailScopeAcceptance.Enabled)
        {
            DetailLayout.RowDefinitions.Insert(1, new RowDefinition(GridLength.Auto));
            Grid.SetRow(DetailsScroll, 2);
            Grid.SetRow(PreviewFooter, 3);
            var controls = new Development.DetailScopeAcceptanceControls(viewModel);
            DetailLayout.Add(controls, 0, 1);
        }
#endif
    }

    protected override void OnAppearing()
    {
        _viewModel.ActivateDetails();
        UpdateDetailLayout();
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
    private void RefreshCountdown(object sender, EventArgs args)
    {
        _viewModel.CatalogItem?.RefreshCountdown(DateTimeOffset.UtcNow);
        _viewModel.RefreshSelectionPrice();
    }
    private void CurrencyChanged(object sender, System.ComponentModel.PropertyChangedEventArgs args)
        => _viewModel.RefreshPromotionDetails();

    private bool _arrangingDetails;
    private bool? _wideDetails;
    private void OnPageSizeChanged(object sender, EventArgs e) => UpdateDetailLayout();
    private void OnDetailsSizeChanged(object sender, EventArgs e) => UpdateDetailLayout();
    private void UpdateDetailLayout()
    {
        if (_arrangingDetails || _viewModel is null || ProductOverview is null || Width <= 0 || Height <= 0) return;
        _arrangingDetails = true;
        try
        {
            var preview = _viewModel.IsPreview;
            var availableWidth = Math.Max(1, Width - Padding.Left - Padding.Right);
            var availableHeight = Math.Max(1, Height - Padding.Top - Padding.Bottom);
            var phonePreview = preview && OperatingSystem.IsAndroid();
            ShopIdentityFrame.MaximumWidthRequest = Math.Min(520, Math.Max(1, availableWidth - 78));
            ContentContainer.WidthRequest = preview ? Math.Min(1160, availableWidth) : -1;
            ContentContainer.HeightRequest = preview && !phonePreview ? Math.Min(780, availableHeight) : -1;
            ContentContainer.HorizontalOptions = preview ? LayoutOptions.Center : LayoutOptions.Fill;
            ContentContainer.VerticalOptions = preview && !phonePreview ? LayoutOptions.Center : LayoutOptions.Fill;
            var bodyWidth = DetailsScroll.Width > 0 ? DetailsScroll.Width : Math.Min(1160, availableWidth);
            var wide = bodyWidth >= 900;
            if (_wideDetails != wide)
            {
                _wideDetails = wide;
                ProductOverview.ColumnDefinitions.Clear();
                ProductOverview.ColumnDefinitions.Add(new ColumnDefinition(new GridLength(wide ? 80 : 64)));
                ProductOverview.ColumnDefinitions.Add(new ColumnDefinition(new GridLength(wide ? 5 : 1, GridUnitType.Star)));
                if (wide) ProductOverview.ColumnDefinitions.Add(new ColumnDefinition(new GridLength(4, GridUnitType.Star)));
                ThumbnailRail.WidthRequest = wide ? 80 : 64;
                Grid.SetColumn(ProductSummary, wide ? 2 : 0);
                Grid.SetRow(ProductSummary, wide ? 0 : 1);
                Grid.SetColumnSpan(ProductSummary, wide ? 1 : 2);
                if (PromotionPanel.Parent is VerticalStackLayout old) old.Children.Remove(PromotionPanel);
                if (wide) PictureColumn.Children.Add(PromotionPanel);
                else DetailsBody.Children.Add(PromotionPanel);
                ProductTitle.FontSize = wide ? 28 : 24;
            }
            var pictureWidth = wide ? (bodyWidth - 152) * 5 / 9 - 24 : bodyWidth - 144;
            var size = Math.Max(1, Math.Min(wide ? 420 : 300, pictureWidth));
            ProductPicture.WidthRequest = size;
            ProductPicture.HeightRequest = size;
        }
        finally { _arrangingDetails = false; }
    }
}
