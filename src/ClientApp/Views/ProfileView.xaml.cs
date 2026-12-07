namespace eShop.ClientApp.Views;

using eShop.ClientApp.Services.PersonalLedger;

public partial class ProfileView
{
    private readonly Services.Shops.IShopContext _shops;
    private readonly ShopCustomerViewModel _shopCustomer;
    private readonly ProfileViewModel _profile;
    private readonly ProfileNavigationHost _platformContent;
    private readonly ShopCustomerView _shopContent;
    private readonly CustomerHeaderView _customerHeader;
    private readonly Services.Pos.IPosMemberCheckoutService _memberApi;
    private readonly Services.Identity.CustomerContext _customers;
    private readonly Services.PersonalLedger.LedgerSyncService _ledgerSync;
    private readonly Services.Shops.ShopRegistrationService _ledgerAi;
    private readonly ProfileLifeTipsView _lifeTips = new();
    private readonly ProfileConsumptionCalendarView _consumptionCalendar = new();
    private readonly Button _platformConsumption = ProfileConsumptionCalendarView.CalendarAction("查看平台消费");
    private readonly Label _overviewSignedOut = BusinessPageTypography.Body("登录后可查看个人消费日历。");
    private readonly LedgerStore _calendarStore = new(Path.Combine(FileSystem.AppDataDirectory, "personal-ledger"));
    private CancellationTokenSource _lifeTipsRequest;
    private bool _profileVisible;
    private int _calendarRequest;
    private int _platformCalendarRequest;
    private CancellationTokenSource _communityProfileRequest=new();
    private Services.Identity.CustomerContext.Scope _communityProfileAccount;
    protected override bool InitializeViewModelOnAppearing => _shops.CurrentShopId is null;
    protected override bool RefreshCurrencyOnAppearing => _shops.CurrentShopId is null;
    public ProfileView(ProfileViewModel viewModel, Services.Shops.IShopContext shops, ShopCustomerViewModel shopCustomer, CatalogViewModel catalog,
        Services.Pos.IPosMemberCheckoutService memberApi,Services.Identity.CustomerContext customers,Services.PersonalLedger.LedgerSyncService ledgerSync,Services.Shops.ShopRegistrationService ledgerAi)
    {
        _memberApi=memberApi;_customers=customers;_ledgerSync=ledgerSync;_ledgerAi=ledgerAi;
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
        _platformConsumption.IsVisible = false;
        _platformConsumption.HorizontalOptions = LayoutOptions.Start;
        _platformConsumption.Clicked += async (_, _) =>
        {
            var scope = _customers.Current.Scope;
            if (_profileVisible && _platformConsumption.IsVisible && scope.IsAuthenticated && !_shops.CurrentShopId.HasValue)
                await Navigation.PushAsync(new PlatformConsumptionPage(_customers, scope, _ledgerAi));
        };
        _platformContent = new ProfileNavigationHost("我的", [
            new("overview", "我的概览", "\uf015", Section(_overviewSignedOut, _lifeTips, _platformConsumption, _consumptionCalendar), Collapsible: false),
            new("personal","个人资料","\uf2bd",Section(ProfileIdentityLoading,ProfileIdentityCard,ProfilePersonalCard)),
            new("member","会员付款码","\uf029",ActionCard("向收银员出示付款码，核对本单店铺和金额。","打开付款码",new Command(async()=>await OpenMemberAsync()))),
            new("addresses","地址簿","\uf2b9",addresses,ProfileAddressAccordion),
            new("security","账户与安全","\uf023",Section(password,
                ActionCard("查看当前账号的有效登录会话，可退出其他设备。","登录设备",new Command(async()=>await Shell.Current.GoToAsync("AccountDevices")))),ProfilePasswordAccordion),
            new("orders","订单与服务","\uf03a",Section(ProfileOrdersEntry,ProfileApplyShopEntry)),
            new("trade-reminders","交易提醒","\uf0f3",ActionCard("查看可自提、预约变动和退款进度。","打开交易提醒",new Command(async()=>await Shell.Current.GoToAsync("TradeReminders")))),
            new("community","本小区服务","\uf0c0",ActionCard("查看团长办公信息、提交服务事项并跟进进度。","打开本小区服务",new Command(async()=>await Shell.Current.GoToAsync("CommunityService")))),
            new("ledger","小账本","\uf02d",ActionCard("汇总个人收支，导入微信、支付宝账单并核对平台消费。","打开小账本",new Command(async()=>await OpenLedgerAsync())),Collapsible:false),
            new("settings","设置与用量","\uf013",Section(ActionCard("管理应用偏好与显示设置。","打开设置",viewModel.OpenSettingsCommand),ProfileMapUsage))
        ]);
        original.Content=null;
        _shopContent = new ShopCustomerView(shopCustomer,OpenMemberAsync);
        _customerHeader = new CustomerHeaderView { BindingContext = catalog };
        Content = new Grid { Children = { _platformContent, _shopContent } };
    }

    private Task OpenMemberAsync()=>Navigation.PushModalAsync(new PosMemberCheckoutPage(_memberApi,_customers,_shops));
    private Task OpenLedgerAsync()=>Navigation.PushAsync(new PersonalLedgerPage(_customers,_memberApi,_ledgerSync,_ledgerAi));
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
        _profileVisible = true;
        UpdateScope(); _shops.ShopChanged += ShopChanged;
        base.OnAppearing();
        _customers.Changed+=CommunityProfileIdentityChanged;
        await Task.WhenAll(RefreshCommunityProfileAsync(), RefreshLifeTipsAsync(), RefreshOverviewCalendarsAsync());
        if (_shops.CurrentShopId is not null) await _shopCustomer.ActivateAsync();
    }
    protected override void OnDisappearing()
    {
        _profileVisible = false;
        _lifeTipsRequest?.Cancel();
        _lifeTips.Show([]);
        _calendarRequest++;
        _consumptionCalendar.Clear();
        _platformCalendarRequest++;
        _platformConsumption.IsVisible = false;
        _customers.Changed-=CommunityProfileIdentityChanged;_communityProfileRequest.Cancel();_profile.ClearCommunityProfile();
        _shops.ShopChanged -= ShopChanged; _shopCustomer.Deactivate(); base.OnDisappearing();
    }
    private void CommunityProfileIdentityChanged()
    {
        if(_customers.IsCurrent(_communityProfileAccount))return;
        _communityProfileRequest.Cancel();_profile.ClearCommunityProfile();
        Dispatcher.Dispatch(async()=>await Task.WhenAll(RefreshCommunityProfileAsync(), RefreshLifeTipsAsync(), RefreshOverviewCalendarsAsync()));
    }
    private async Task RefreshCommunityProfileAsync()
    {
        _communityProfileRequest.Cancel();_communityProfileRequest.Dispose();_communityProfileRequest=new();
        var ct=_communityProfileRequest.Token;var account=_customers.Current.Scope;_communityProfileAccount=account;
        _profile.ClearCommunityProfile();
        if(!account.IsAuthenticated||_shops.CurrentShopId.HasValue)return;
        try
        {
            var role=await _ledgerAi.CommunityAsync<eShop.Community.CommunityAccess>("/access",ct);
            ct.ThrowIfCancellationRequested();if(_customers.IsCurrent(account))_profile.ApplyCommunityProfile(account.UserId,role);
        }
        catch(OperationCanceledException)when(ct.IsCancellationRequested){}
        catch(Exception error){System.Diagnostics.Debug.WriteLine($"[Profile] Appointment lookup failed: {error.GetType().Name}");}
    }
    private void UpdateScope()
    {
        var inShop = _shops.CurrentShopId is not null;
        _platformContent.IsVisible = !inShop; _shopContent.IsVisible = inShop;
        // The header already follows platform/shop context. Never fall back to Shell's large page title.
        Shell.SetTitleView(this, _customerHeader);
    }
    private void ShopChanged(object sender, EventArgs e) => Dispatcher.Dispatch(async () =>
    {
        UpdateScope();
        var dashboard = Task.WhenAll(RefreshLifeTipsAsync(), RefreshOverviewCalendarsAsync());
        if (_shops.CurrentShopId is not null) await _shopCustomer.ActivateAsync();
        else
        {
            _shopCustomer.Deactivate();
            try { await _profile.InitializeAsyncCommand.ExecuteAsync(null); }
            catch (Exception error) { _profile.ProfileMessage = "平台资料暂时无法加载，请重新打开我的页面。"; System.Diagnostics.Debug.WriteLine(error); }
        }
        await dashboard;
    });

    private async Task RefreshLifeTipsAsync()
    {
        _lifeTipsRequest?.Cancel();
        _lifeTips.Show([]);
        var scope = _customers.Current.Scope;
        if (!_profileVisible || _shops.CurrentShopId.HasValue || !scope.IsAuthenticated || scope.Environment.UseMocks) return;

        using var request = new CancellationTokenSource();
        _lifeTipsRequest = request;
        try
        {
            var tips = await _ledgerAi.GetTodayLifeTipsAsync(request.Token);
            if (!request.IsCancellationRequested && _profileVisible && !_shops.CurrentShopId.HasValue && _customers.IsCurrent(scope))
                _lifeTips.Show(tips);
        }
        catch (Exception error) when (error is HttpRequestException or System.Text.Json.JsonException or OperationCanceledException)
        {
            // The profile remains available if the tip feed cannot be loaded.
        }
        finally
        {
            if (_lifeTipsRequest == request) _lifeTipsRequest = null;
        }
    }

    private async Task RefreshConsumptionCalendarAsync()
    {
        var revision = ++_calendarRequest;
        _consumptionCalendar.Clear();
        var scope = _customers.Current.Scope;
        bool IsCurrent() => _profileVisible && !_shops.CurrentShopId.HasValue && _customers.IsCurrent(scope) && revision == _calendarRequest;
        _overviewSignedOut.IsVisible = !scope.IsAuthenticated;
        if (!scope.IsAuthenticated || !IsCurrent()) return;
        try
        {
            var privacy = LedgerPrivacyGate.ForOwner(LedgerSyncService.Owner(scope));
            await privacy.InitializeAsync();
            if (!IsCurrent()) return;
            if (privacy.IsLocked)
            {
                _consumptionCalendar.ShowMessage("已启用小账本隐私锁。", async () =>
                {
                    if (IsCurrent()) await Navigation.PushAsync(new ProtectedConsumptionCalendarPage(_customers, scope, privacy, _calendarStore));
                });
                return;
            }
            var entries = await ProtectedConsumptionCalendarPage.ReadAsync(_calendarStore, scope);
            if (IsCurrent()) _consumptionCalendar.Show(entries);
        }
        catch (Exception error)
        {
            if (IsCurrent()) _consumptionCalendar.ShowMessage("暂时无法读取消费记录，请到小账本核对后重试。");
            System.Diagnostics.Debug.WriteLine($"[Profile] Consumption calendar unavailable: {error.GetType().Name}");
        }
    }

    private Task RefreshOverviewCalendarsAsync() =>
        Task.WhenAll(RefreshConsumptionCalendarAsync(), RefreshPlatformConsumptionAsync());

    private async Task RefreshPlatformConsumptionAsync()
    {
        var revision = ++_platformCalendarRequest;
        _platformConsumption.IsVisible = false;
        var scope = _customers.Current.Scope;
        if (!_profileVisible || _shops.CurrentShopId.HasValue || !scope.IsAuthenticated || scope.Environment.UseMocks) return;
        try
        {
            var availability = await _ledgerAi.GetPlatformConsumptionAsync(null, CancellationToken.None);
            if (_profileVisible && !_shops.CurrentShopId.HasValue && _customers.IsCurrent(scope) && revision == _platformCalendarRequest)
                _platformConsumption.IsVisible = availability.Available;
        }
        catch (Exception error)
        {
            System.Diagnostics.Debug.WriteLine($"[Profile] Platform consumption availability: {error.GetType().Name}");
        }
    }

    private void PasswordRevealPressed(object sender, EventArgs e)
    {
        if (BindingContext is ProfileViewModel vm) vm.ShowPasswordCommand.Execute(null);
    }

    private void PasswordRevealReleased(object sender, EventArgs e)
    {
        if (BindingContext is ProfileViewModel vm) vm.HidePasswordCommand.Execute(null);
    }
}
