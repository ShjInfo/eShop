namespace eShop.ClientApp.Views;

public partial class PlatformShopListView : ContentPageBase
{
    public PlatformShopListView(PlatformShopListViewModel viewModel)
    {
        BindingContext = viewModel;
        InitializeComponent();
        AdminNavigationHost.WrapChild(this, "applications");
    }
    private async void OnDetailsClicked(object sender, EventArgs e)
    {
        if (sender is Button { CommandParameter: Models.Shops.ManagedShop shop } && BindingContext is PlatformShopListViewModel vm)
            await vm.OpenDetailsCommand.ExecuteAsync(shop);
    }

    private async void OnStorefrontModerationClicked(object sender, EventArgs e)
    {
        if (sender is not Button { CommandParameter: Models.Shops.ManagedShop shop } ||
            Handler?.MauiContext?.Services is not { } services) return;
        var service = services.GetRequiredService<Services.Shops.ShopRegistrationService>();
        try
        {
            var draft = await service.ReadStorefrontModerationAsync(shop.Id, CancellationToken.None);
            if (draft.Revision == Guid.Empty)
            {
                await DisplayAlertAsync("装修审核", "店铺尚未保存装修。", "关闭");
                return;
            }
            var stack = new VerticalStackLayout { Padding = 20, Spacing = 12 };
            var page = new ContentPage { Title = shop.Name + " · 装修审核", Content = new ScrollView { Content = stack } };
            stack.Children.Add(new Label { Text = draft.Announcement ?? "无公告" });
            var state = new Label { Text = draft.Hidden ? $"已下架 · {draft.ModerationReason}" : "已发布" };
            stack.Children.Add(state);
            foreach (var key in new[] { draft.LogoKey, draft.CoverKey }.OfType<Guid>())
            {
                var bytes = await service.ReadModerationImageAsync(shop.Id, key, CancellationToken.None);
                stack.Children.Add(new Image { Source = ImageSource.FromStream(() => new MemoryStream(bytes)),
                    HeightRequest = 120, Aspect = Aspect.AspectFit, HorizontalOptions = LayoutOptions.Start });
            }
            if (draft.Featured.Length != 0)
                stack.Children.Add(new Label { Text = "推荐商品 · " + string.Join("、", draft.Featured.Select(x => x.Name)) });
            var action = new Button { Text = draft.Hidden ? "恢复发布" : "下架装修", HorizontalOptions = LayoutOptions.Start };
            action.Clicked += async (_, _) =>
            {
                var reason = await page.DisplayPromptAsync(action.Text, "填写审核原因", "确认", "取消", maxLength: 500);
                if (string.IsNullOrWhiteSpace(reason)) return;
                action.IsEnabled = false;
                try
                {
                    draft = await service.ModerateStorefrontAsync(shop.Id, new(draft.Revision, !draft.Hidden, reason), CancellationToken.None);
                    state.Text = draft.Hidden ? $"已下架 · {draft.ModerationReason}" : "已恢复发布";
                    action.Text = draft.Hidden ? "恢复发布" : "下架装修";
                }
                catch (Exception error) when (error is Services.Shops.ShopOperationsRequestException or HttpRequestException)
                { await page.DisplayAlertAsync("装修审核", error.Message, "关闭"); }
                finally { action.IsEnabled = true; }
            };
            stack.Children.Add(action);
            await Navigation.PushAsync(page);
        }
        catch (Exception error) when (error is Services.Shops.ShopOperationsRequestException or HttpRequestException)
        { await DisplayAlertAsync("装修审核", error.Message, "关闭"); }
    }
    private async void OnInitializeClicked(object sender,EventArgs e)
    {
        if(sender is Button {CommandParameter:Models.Shops.ManagedShop shop}&&BindingContext is PlatformShopListViewModel vm)
            await vm.InitializeShopCommand.ExecuteAsync(shop);
    }
    private async void OnPrimaryActionClicked(object sender,EventArgs e)
    {
        if(sender is Button {CommandParameter:Models.Shops.ManagedShop shop}&&BindingContext is PlatformShopListViewModel vm)
            await vm.PrimaryActionCommand.ExecuteAsync(shop);
    }
    protected override void OnDisappearing()
    {
        (BindingContext as PlatformShopListViewModel)?.Stop();
        base.OnDisappearing();
    }
}
