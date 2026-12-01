using System.Collections;
using eShop.ClientApp.Models.Orders;
using eShop.ClientApp.Services;
using eShop.ClientApp.Services.AppEnvironment;
using eShop.ClientApp.Services.Shops;
using eShop.ClientApp.ViewModels.Base;
using eShop.Shop.API;

namespace eShop.ClientApp.ViewModels;

public partial class MyOrdersViewModel : ViewModelBase
{
    private readonly IAppEnvironmentService _appEnvironmentService;
    private readonly ObservableCollectionEx<Order> _orders = new();
    private readonly ShopRegistrationService _shops;
    public ObservableCollectionEx<PosCustomerOrderRow> PosOrders { get; } = new();
    [ObservableProperty] private string _posNotice;
    [ObservableProperty] private string _orderNotice;
    [ObservableProperty] private bool _hasMorePosOrders;
    public bool ShowPosOrders => string.IsNullOrWhiteSpace(_addressFilter);
    public bool ShowEmptyOrders => _orders.Count == 0 && PosOrders.Count == 0 && !IsBusy;

    [ObservableProperty] private Order _selectedOrder;

    public MyOrdersViewModel(IAppEnvironmentService appEnvironmentService, INavigationService navigationService, ShopRegistrationService shops)
        : base(navigationService)
    {
        _appEnvironmentService = appEnvironmentService;
        _shops = shops;
    }

    public IList<Order> Orders => _orders;
    [RelayCommand] private Task StoreOrdersAsync()=>NavigationService.NavigateToAsync("StoreCheckout",new Dictionary<string,object>{{"section","orders"}});

    private string _addressFilter;
    public override Task InitializeAsync() => RefreshAsync();
    public override void ApplyQueryAttributes(IDictionary<string, object> query)
    {
        _addressFilter = query.TryGetValue("Address", out var address) ? address?.ToString() : null;
        OnPropertyChanged(nameof(ShowPosOrders));
    }

    [RelayCommand]
    private async Task RefreshAsync()
    {
        if (IsBusy)
        {
            return;
        }

        await IsBusyFor(async () =>
        {
            PosOrders.Clear();
            HasMorePosOrders = false;
            OrderNotice="";
            _orders.Clear();
            try
            {
                var orders = await _appEnvironmentService.OrderService.GetOrdersAsync();
                _orders.ReloadData(string.IsNullOrWhiteSpace(_addressFilter) ? orders : orders.Where(order => order.AddressId?.ToString() == _addressFilter));
            }
            catch (eShop.ClientApp.Exceptions.ServiceAuthenticationException)
            { OrderNotice="平台订单认证失败，请重新登录后重试；店铺订单可从下方入口单独查看。"; }
            catch (Exception error) when (error is HttpRequestException or TaskCanceledException)
            { OrderNotice="平台订单暂时无法加载，请稍后刷新重试；店铺订单可从下方入口单独查看。"; }
            if (ShowPosOrders)
                await LoadPosAsync(null);
        });
        OnPropertyChanged(nameof(ShowEmptyOrders));
    }

    private async Task LoadPosAsync(PosCustomerOrderRow after)
    {
        try
        {
            var page = await _shops.GetPosCustomerOrdersAsync(after, CancellationToken.None);
            foreach (var order in page.Orders) PosOrders.Add(order);
            HasMorePosOrders = page.HasNext;
            PosNotice = page.UnavailableShops == 0 ? "" : "部分门店暂不可访问，刷新后可重试。";
        }
        catch (Exception error) when (error is HttpRequestException or ShopOperationsRequestException or InvalidOperationException or TaskCanceledException or eShop.ClientApp.Exceptions.ServiceAuthenticationException)
        {
            PosNotice = "暂无法读取线下订单，请刷新重试。";
        }
    }

    [RelayCommand]
    private Task MorePosAsync() => IsBusy ? Task.CompletedTask : IsBusyFor(() => LoadPosAsync(PosOrders.LastOrDefault()));

    internal Task<PosCustomerOrderDetail> ReadPosAsync(PosCustomerOrderRow order) =>
        _shops.GetPosCustomerOrderAsync(order.ShopId, order.SaleKey, CancellationToken.None);

    internal Task<PosMemberIdentity> GetMemberAsync(int shop) => _shops.GetPosMemberCodeAsync(shop, CancellationToken.None);

    internal async Task ClaimPosAsync(string value)
    {
        var parts = (value ?? "").Trim().Split(':');
        if (parts.Length != 3 || parts[0] != "ESHOP-POS" || !int.TryParse(parts[1], out var shop) || shop <= 0 ||
            !Guid.TryParseExact(parts[2], "N", out var code) || code == Guid.Empty)
            throw new FormatException("请扫描店铺 POS 小票二维码，或输入完整认领码。");
        await _shops.ClaimPosCustomerOrderAsync(shop, code, CancellationToken.None);
        await RefreshAsync();
    }

    internal Task ReviewPosAsync(PosCustomerOrderRow order, long product, string comment, int? rating) =>
        _shops.SavePosCustomerReviewAsync(order.ShopId, order.SaleKey, product, new(comment, rating), CancellationToken.None);

    [RelayCommand]
    private async Task OrderDetailAsync(Order order)
    {
        SelectedOrder = null;
        if (order is null || IsBusy)
        {
            return;
        }

        await NavigationService.NavigateToAsync(
            "OrderDetail",
            new Dictionary<string, object> { { nameof(Order.OrderNumber), order.OrderNumber } });
    }
}
