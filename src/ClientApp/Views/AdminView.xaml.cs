namespace eShop.ClientApp.Views;

public partial class AdminView : ContentPageBase, IQueryAttributable
{
    private CancellationTokenSource _openingCheck;
    private readonly Services.Shops.ShopRegistrationService _registration;
    private readonly Label _openingStatus = new() { AutomationId="OpeningEntryStatus",LineBreakMode=LineBreakMode.WordWrap };
    private readonly Button _continueOpening = new() {Text="继续开店设置",AutomationId="ContinueOpeningSetup",IsVisible=false,HorizontalOptions=LayoutOptions.Start};
    private readonly HashSet<int> _autoOpenedShops = [];
    private int? _openingShopId;
    private readonly AdminNavigationViewModel _navigation=AdminNavigationHost.CreateNavigation();
    public AdminView(Services.Shops.ShopRegistrationService registration)
    {
        _registration=registration;
        InitializeComponent();BindingContext=_navigation;
        if (EditorScroll.Content is Layout content)
        {
            content.Children.Insert(0,_openingStatus);
            content.Children.Insert(1,_continueOpening);
        }
        _continueOpening.Clicked+=async(_,_)=>
        {
            if(_openingShopId is {} id)await Shell.Current.GoToAsync($"ShopInventoryOpening?shopId={id}");
        };
        var editor = Content;
        Content = null;
        Content = new AdminNavigationHost(this, editor, _navigation,
            key => AdminNavigationHost.NavigateAsync(_navigation, key));
    }

    public void ApplyQueryAttributes(IDictionary<string, object> query)
    {
        ConfigureAccess();
        if (query.TryGetValue("section", out var section) && section is string key)
            _navigation.SetCurrentSection(key);
    }

    protected override async void OnAppearing()
    {
        base.OnAppearing();
        ConfigureAccess();
        _navigation.SetViewport(Width);
        _openingCheck?.Cancel();
        _openingCheck = new CancellationTokenSource(TimeSpan.FromSeconds(12));
        var token = _openingCheck.Token;
        _openingShopId=null;
        _continueOpening.IsVisible=false;
        try
        {
            var service = _registration;
            if (service is null || (Shell.Current as AppShell)?.IsShopAdmin != true) return;
            _openingStatus.Text="正在读取本店开店进度…";
            var owners = (await service.GetOperationsDirectoryAsync(token)).Where(shop => shop.Role == "Owner").ToArray();
            if (owners.Length != 1) {_openingStatus.Text="";return;}
            var shop = owners[0];
            var state = await service.GetOperationAsync<eShop.Shop.API.ShopCapabilitiesDto>(new(shop.Id,shop.Name,false),"/capabilities",token);
            token.ThrowIfCancellationRequested();
            if (!state.InventoryEnabled)
            {
                _openingShopId=shop.Id;
                _continueOpening.IsVisible=true;
                _openingStatus.Text=$"{shop.Name} · 开店设置尚未完成，已保存的草稿可继续填写。";
                if(_autoOpenedShops.Add(shop.Id))await Shell.Current.GoToAsync($"ShopInventoryOpening?shopId={shop.Id}");
            }
            else _openingStatus.Text="";
        }
        catch (OperationCanceledException) { }
        catch (Exception error) {_openingStatus.Text="暂时无法读取开店进度，请重新进入经营后台重试。";System.Diagnostics.Debug.WriteLine($"Opening wizard check failed: {error.GetType().Name}");}
    }

    protected override void OnDisappearing()
    {
        _openingCheck?.Cancel();
        _openingCheck?.Dispose();
        _openingCheck=null;
        base.OnDisappearing();
    }

    private void ConfigureAccess()
    {
        _navigation.RestoreGroupExpansion();
        var shell = Shell.Current as AppShell;
        _navigation.ConfigureAccess(shell?.IsPlatformAdmin == true, shell?.IsShopAdmin == true, shell?.ShopStaffOnly == true);
    }

    private Task SaveAsync(string title, string name)
        => DisplayAlertAsync(title, $"已准备保存：{name}", "确定");

    private async void OnSaveCheckoutClicked(object sender, EventArgs e)
        => await SaveAsync("结算属性", CheckoutNameEntry.Text ?? "未命名");

    private void OnProductAttributeKindChanged(object sender, EventArgs e)
    {
        if (ProductAttributeValueEntry is null || ProductAttributeBooleanEditor is null) return;
        var kind = ProductAttributeKindPicker.SelectedIndex;
        ProductAttributeValueEntry.IsVisible = kind != 2;
        ProductAttributeBooleanEditor.IsVisible = kind == 2;
        ProductAttributeValueEntry.Keyboard = kind == 1 ? Keyboard.Numeric : Keyboard.Default;
        ProductAttributeValueEntry.Placeholder = kind == 1 ? "数字值" : "枚举选项，例如红色；蓝色";
    }

    private async void OnSaveProductAttributeClicked(object sender, EventArgs e)
    {
        var name = $"{ProductAttributeNameEntry.Text ?? "未命名"}（{ProductAttributeKindPicker.SelectedItem}）";
        if (ProductAttributeKindPicker.SelectedIndex == 0)
        {
            var options = (ProductAttributeValueEntry.Text ?? "").Split('；', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);
            if (options.Length == 0)
            {
                await DisplayAlertAsync("商品属性", "请填写至少一个枚举选项。", "确定");
                return;
            }
            name += "\n" + string.Join("\n", options);
        }
        await SaveAsync("商品属性", name);
    }

    private async void OnSaveCombinationClicked(object sender, EventArgs e)
        => await SaveAsync("属性组合", CombinationNameEntry.Text ?? "未命名");
}
