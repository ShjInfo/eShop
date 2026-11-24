namespace eShop.ClientApp.Views;

public partial class ProfileView : IQueryAttributable
{
    public void ApplyQueryAttributes(IDictionary<string,object> query)
    {
        if(!query.TryGetValue("section",out var section)||section?.ToString()!="cart")return;
        UpdateScope();
        if(_shops.CurrentShopId.HasValue)_shopContent.ShowCart();
        else ((ProfileNavigationHost)_platformContent).Select("cart");
    }
    private readonly Services.Shops.IShopContext _shops;
    private readonly ShopCustomerViewModel _shopCustomer;
    private readonly ProfileViewModel _profile;
    private readonly View _platformContent;
    private readonly ShopCustomerView _shopContent;
    private readonly CustomerHeaderView _shopHeader;
    protected override bool InitializeViewModelOnAppearing => _shops.CurrentShopId is null;
    protected override bool RefreshCurrencyOnAppearing => _shops.CurrentShopId is null;
    public ProfileView(ProfileViewModel viewModel, Services.Shops.IShopContext shops, ShopCustomerViewModel shopCustomer, CatalogViewModel catalog)
    {
        _shops = shops; _shopCustomer = shopCustomer; _profile = viewModel;
        BindingContext = viewModel;
        InitializeComponent();
        var original = (ScrollView)Content;
        var blocks = (VerticalStackLayout)original.Content;
        blocks.Children.Clear();
        var personal = (VerticalStackLayout)ProfilePersonalCard.Content;
        personal.Children.Remove(ProfilePasswordAccordion);
        personal.Children.Remove(ProfileAddressAccordion);
        // The navigation accordion supplies the section title; keep the existing field expanders.
        ((View)personal.Children[0]).IsVisible=false;
        ((View)personal.Children[1]).IsVisible=false;
        var password = new Border { Style=ProfilePersonalCard.Style,Content=ProfilePasswordAccordion };
        var addresses = new Border { Style=ProfilePersonalCard.Style,Content=ProfileAddressAccordion };
        _platformContent = new ProfileNavigationHost("我的", [
            new("personal","个人资料","\uf2bd",Section(ProfileIdentityLoading,ProfileIdentityCard,ProfilePersonalCard)),
            new("addresses","地址簿","\uf2b9",addresses,ProfileAddressAccordion),
            new("security","账户与安全","\uf023",Section(password,
                ActionCard("查看当前账号的有效登录会话，可退出其他设备。","登录设备",new Command(async()=>await Shell.Current.GoToAsync("AccountDevices")))),ProfilePasswordAccordion),
            new("cart","购物车","\uf07a",ProfileCheckoutEntry),
            new("orders","订单与服务","\uf03a",Section(ProfileOrdersEntry,ProfileApplyShopEntry,
                ActionCard("仅持有有效事项授权的已登记顾问可处理店铺咨询。","财务顾问工作台",new Command(async()=>await Shell.Current.GoToAsync("FinancialAdvisorWorkspace"))))),
            new("messages","消息与私信","\uf0e0",ActionCard("查看当前账号收到的私信和通知。","查看私信",catalog.ViewNotificationsCommand)),
            new("settings","设置与用量","\uf013",Section(ActionCard("管理应用偏好与显示设置。","打开设置",viewModel.OpenSettingsCommand),ProfileMapUsage))
        ]);
        original.Content=null;
        _shopContent = new ShopCustomerView(shopCustomer);
        _shopHeader = new CustomerHeaderView { BindingContext = catalog };
        Content = new Grid { Children = { _platformContent, _shopContent } };
    }
    private static VerticalStackLayout Section(params View[] views)
    {
        var result=new VerticalStackLayout {Spacing=12};
        foreach(var view in views)result.Add(view);
        return result;
    }
    private View ActionCard(string hint,string action,System.Windows.Input.ICommand command)
    {
        return new VerticalStackLayout {Spacing=12,Padding=8,Children={
            new Label {Text=hint,FontSize=13,TextColor=Color.FromArgb("#6B7280")},
            new Button {Text=action,Command=command,Style=(Style)Resources["PrimaryButtonStyle"],HorizontalOptions=LayoutOptions.Start,MinimumHeightRequest=44}
        }};
    }
    protected override async void OnAppearing()
    {
        UpdateScope(); _shops.ShopChanged += ShopChanged;
        base.OnAppearing();
        if (_shops.CurrentShopId is not null) await _shopCustomer.ActivateAsync();
    }
    protected override void OnDisappearing()
    {
        _shops.ShopChanged -= ShopChanged; _shopCustomer.Deactivate(); base.OnDisappearing();
    }
    private void UpdateScope()
    {
        var inShop = _shops.CurrentShopId is not null;
        _platformContent.IsVisible = !inShop; _shopContent.IsVisible = inShop;
        Shell.SetTitleView(this, _shopHeader);
    }
    private void ShopChanged(object sender, EventArgs e) => Dispatcher.Dispatch(async () =>
    {
        UpdateScope();
        if (_shops.CurrentShopId is not null) await _shopCustomer.ActivateAsync();
        else
        {
            _shopCustomer.Deactivate();
            try { await _profile.InitializeAsyncCommand.ExecuteAsync(null); }
            catch (Exception error) { _profile.ProfileMessage = "平台资料暂时无法加载，请重新打开我的页面。"; System.Diagnostics.Debug.WriteLine(error); }
        }
    });

    private void PasswordRevealPressed(object sender, EventArgs e)
    {
        if (BindingContext is ProfileViewModel vm) vm.ShowPasswordCommand.Execute(null);
    }

    private void PasswordRevealReleased(object sender, EventArgs e)
    {
        if (BindingContext is ProfileViewModel vm) vm.HidePasswordCommand.Execute(null);
    }
}
