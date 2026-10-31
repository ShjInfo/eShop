using eShop.ClientApp.Models.Orders;
using System.Collections;
using eShop.ClientApp.Services;
using eShop.ClientApp.Services.AppEnvironment;
using eShop.ClientApp.ViewModels.Base;

namespace eShop.ClientApp.ViewModels;

public partial class MyOrdersViewModel : ViewModelBase
{
    private readonly IAppEnvironmentService _appEnvironmentService;
    private readonly ObservableCollectionEx<Order> _orders = new();

    [ObservableProperty] private Order _selectedOrder;

    public MyOrdersViewModel(IAppEnvironmentService appEnvironmentService, INavigationService navigationService)
        : base(navigationService)
    {
        _appEnvironmentService = appEnvironmentService;
    }

    public IList<Order> Orders => _orders;

    private string _addressFilter;
    public override Task InitializeAsync() => RefreshAsync();
    public override void ApplyQueryAttributes(IDictionary<string, object> query) { if (query.TryGetValue("Address", out var address)) _addressFilter = address?.ToString(); }

    [RelayCommand]
    private async Task RefreshAsync()
    {
        if (IsBusy)
        {
            return;
        }

        await IsBusyFor(async () =>
        {
            var orders = await _appEnvironmentService.OrderService.GetOrdersAsync();
            _orders.ReloadData(string.IsNullOrWhiteSpace(_addressFilter) ? orders : orders.Where(order => order.AddressId?.ToString() == _addressFilter));
        });
    }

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
