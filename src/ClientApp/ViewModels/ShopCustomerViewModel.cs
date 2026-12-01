using System.Collections.ObjectModel;
using eShop.ClientApp.Services.Identity;
using eShop.ClientApp.Services.Shops;
using eShop.ClientApp.Services.Theme;
using eShop.StoreCommerce;

namespace eShop.ClientApp.ViewModels;

public sealed record ShopCustomerOrder(string Number, string Amount, string Status, string Created)
{
    public IReadOnlyList<ShopCustomerOrderItem> Items { get; init; } = [];
    public string Discount { get; init; } = "";
    public bool HasNoItems => Items.Count == 0;
}
public sealed record ShopCustomerOrderItem(string Name, string Specification, string UnitPrice, string Quantity, string Total, string Components)
{
    public string Picture { get; init; } = "noimage.png";
}
public sealed record ShopCustomerCartItem(StoreCartLine Line, string Price, string Total)
{
    public string Name => Line.Name;
    public string Specification => Line.AttributeText;
    public string Components => Line.Components.Length == 0 ? "" : "组合内含（每组）：" + Line.Contents;
    public string Quantity => Line.Quantity.ToString();
    public bool CanDecrease => Line.Quantity > 1;
    public string Picture => string.IsNullOrWhiteSpace(Line.PictureUrl) ? "noimage.png" : Line.PictureUrl;
}
public sealed record ShopCustomerCoupon(string Name, string Code, string Status, string Expires)
{
    public IReadOnlyList<ShopCustomerCouponUse> History { get; init; } = [];
    public bool HasNoHistory => History.Count == 0;
}
public sealed record ShopCustomerCouponUse(string OrderNumber, string Discount, string Used, string Restored);

public partial class ShopCustomerViewModel(CustomerContext customers, IShopContext shops, IStoreCommerceService commerce,
    eShop.ClientApp.Services.INavigationService navigation = null) : ObservableObject
{
    [RelayCommand] private Task CheckoutAsync() => OpenCheckoutAsync(false);
    [RelayCommand] private Task ViewOrdersAsync() => OpenCheckoutAsync(true);
    private Task OpenCheckoutAsync(bool orders)
    {
        if (!customers.Current.Scope.IsAuthenticated || shops.CurrentShopId is not int shopId) return Task.CompletedTask;
        return navigation?.NavigateToAsync("StoreCheckout",new Dictionary<string,object>
            {{"shopId",shopId},{"lockShop",true},{"section",orders?"orders":"cart"}}) ?? Task.CompletedTask;
    }
    private CancellationTokenSource _request;
    private long _version;
    private bool _active;
    private CustomerContext.Scope _loadedCustomer;
    private ShopDirectoryEntry _loadedShop;
    [ObservableProperty] private string _shopName = "";
    [ObservableProperty] private long _pointsBalance;
    [ObservableProperty] private string _pointsMessage = "";
    [ObservableProperty] private string _customerName = "";
    [ObservableProperty] private string _roleText = "";
    [ObservableProperty] private string _message = "";
    [ObservableProperty] private string _ordersMessage = "";
    [ObservableProperty] private string _ordersTotal = "";
    [ObservableProperty] private string _walletMessage = "";
    [ObservableProperty] private bool _isWorking;
    [ObservableProperty] private string _cartMessage = "";
    [ObservableProperty] private string _cartTotal = "";
    [ObservableProperty] private bool _isCartWorking;
    private StoreCart _cart;
    public ObservableCollection<ShopCustomerCartItem> CartItems { get; } = [];
    public ObservableCollection<ShopCustomerOrder> Orders { get; } = [];
    public ObservableCollection<ShopCustomerCoupon> Coupons { get; } = [];
    public async Task ActivateAsync()
    {
        if (_active && Equals(_loadedCustomer, customers.Current.Scope) && Equals(_loadedShop, shops.CurrentShop)) return;
        if (!_active) { customers.Changed += ContextChanged; shops.ShopChanged += ShopChanged; _active = true; }
        await RefreshAsync();
    }
    public void Deactivate()
    {
        if (_active) { customers.Changed -= ContextChanged; shops.ShopChanged -= ShopChanged; _active = false; }
        _request?.Cancel(); ++_version; IsWorking = false; IsCartWorking = false; CartItems.Clear(); _cart = null; CartTotal = "";
    }
    private void ShopChanged(object sender, EventArgs e) => ContextChanged();
    private void ContextChanged()
    {
        if (Equals(_loadedCustomer, customers.Current.Scope) && Equals(_loadedShop, shops.CurrentShop)) return;
        if (Application.Current?.Dispatcher is { IsDispatchRequired: true } dispatcher) dispatcher.Dispatch(() => _ = RefreshAsync());
        else _ = RefreshAsync();
    }
    [RelayCommand]
    private async Task RefreshAsync()
    {
        _request?.Cancel(); _request = new(); var ct = _request.Token; var version = ++_version;
        var scope = customers.Current.Scope; var shop = shops.CurrentShop;
        _loadedCustomer = scope; _loadedShop = shop;
        Orders.Clear(); Coupons.Clear(); CartItems.Clear(); _cart = null; CartTotal = ""; CartMessage = ""; IsCartWorking = false;
        OrdersMessage = ""; OrdersTotal = ""; WalletMessage = ""; Message = ""; IsWorking = false;PointsBalance=0;PointsMessage="";
        ShopName = shop?.Name ?? ""; CustomerName = customers.Current.Name;
        RoleText = shop is null ? "" : !scope.IsAuthenticated ? "游客" : shop.Role switch {
            "Owner" => "店主", "Cashier" => "收银员", "Staff" => "店员", "Member" => "会员", "Customer" => "普通客户",
            _ => shop.CanManage ? "店铺管理员" : shop.IsStaff ? "店员" : "普通客户" };
        if (shop is null) { Message = "当前为平台页面，未选择店铺。"; return; }
        if (!scope.IsAuthenticated) { Message = "登录后可编辑本店购物车、查看订单和券包。"; return; }
        bool Current() => version == _version && !ct.IsCancellationRequested && customers.IsCurrent(scope) && shops.CurrentShopId == shop.Id;
        IsWorking = true;
        try { await Task.WhenAll(ReadOrders(), ReadWallet(), ReadCart(),ReadPoints()); }
        finally { if (Current()) IsWorking = false; }
        async Task ReadPoints(){try{var points=await commerce.GetStorePointsAsync(shop.Id,ct);if(!Current())return;PointsBalance=points.Balance;PointsMessage=points.IsMember?"仅限本店使用，抵扣条件由本店结算规则核验。":"您尚未加入本店会员。查看积分、购买和领券不会自动入会。";}catch(OperationCanceledException)when(!Current()){}catch(Exception){if(Current())PointsMessage="本店积分暂时无法加载，请刷新重试。";}}
        async Task ReadOrders()
        {
            try
            {
                var rows = await commerce.GetStoreOrdersAsync(shop.Id, ct);
                if (!Current()) return;
                foreach (var row in rows.OrderByDescending(row => row.CreatedOnUtc))
                    Orders.Add(new(row.OrderNumber, CurrencyDisplayState.Current.Format(row.Total, row.CurrencyCode), row.StatusText,
                        DateTime.SpecifyKind(row.CreatedOnUtc, DateTimeKind.Utc).ToLocalTime().ToString("yyyy-MM-dd HH:mm")) {
                        Items = row.Items.Select(item => new ShopCustomerOrderItem(item.ProductName, item.AttributeText,
                            CurrencyDisplayState.Current.Format(item.UnitPrice, row.CurrencyCode), $"× {item.Quantity}",
                            CurrencyDisplayState.Current.Format(item.Total, row.CurrencyCode),
                            item.Components.Length == 0 ? "" : "组合内含（每组）：" + item.Contents) {
                                Picture = string.IsNullOrWhiteSpace(item.PictureUrl) ? "noimage.png" : item.PictureUrl }).ToArray(),
                        Discount = row.CouponDiscount > 0 ? "优惠券抵扣：" + CurrencyDisplayState.Current.Format(row.CouponDiscount, row.CurrencyCode) : ""
                    });
                OrdersMessage = rows.Count == 0 ? "您在本店暂无订单。" : "";
                OrdersTotal = rows.Count == 0 ? "合计 0" : "合计 " + string.Join(" / ", rows.GroupBy(row=>row.CurrencyCode)
                    .Select(group=>CurrencyDisplayState.Current.Format(group.Sum(row=>row.Total),group.Key)));
            }
            catch (OperationCanceledException) when (!Current()) { }
            catch (Exception) { if (Current()) OrdersMessage = "本店订单暂时无法加载，请刷新重试。"; }
        }
        async Task ReadWallet()
        {
            var errors = new List<string>();
            try
            {
                var rows = await commerce.GetCouponWalletAsync(shop.Id, ct);
                if (!Current()) return;
                foreach (var row in rows) Coupons.Add(new(row.Name, row.Code,
                    CouponStatus(row.Status, row.ExpiresOnUtc), LocalExpiry(row.ExpiresOnUtc)) { History = CouponHistory(row.History) });
            }
            catch (OperationCanceledException) when (!Current()) { return; }
            catch (Exception) { errors.Add("活动券暂不可用"); }
            if (!Current()) return;
            try
            {
                var rows = await commerce.GetTaskWalletAsync(shop.Id, ct);
                if (!Current()) return;
                foreach (var row in rows) Coupons.Add(new(row.CouponName + " · " + row.TaskName, row.Code,
                    CouponStatus(row.Status, row.ExpiresOnUtc), LocalExpiry(row.ExpiresOnUtc)) { History = CouponHistory(row.History) });
            }
            catch (OperationCanceledException) when (!Current()) { return; }
            catch (Exception) { errors.Add("任务券暂不可用"); }
            if (Current()) WalletMessage = errors.Count > 0 ? string.Join("；", errors) + "，请刷新重试。" : Coupons.Count == 0 ? "您在本店暂无优惠券。" : "";
        }
        async Task ReadCart()
        {
            try { var cart = await commerce.GetStoreCartAsync(shop.Id, ct); if (Current()) ShowCart(cart,scope,shop.Id); }
            catch (OperationCanceledException) when (!Current()) { }
            catch (Exception) { if (Current()) CartMessage = "本店购物车暂时无法加载，请刷新重试。"; }
        }
    }
    private void ShowCart(StoreCart cart,CustomerContext.Scope scope,int shopId)
    {
        _cart = cart; CartItems.Clear();
        foreach (var line in cart.Items) CartItems.Add(new(line, CurrencyDisplayState.Current.Format(line.UnitPrice,cart.CurrencyCode), CurrencyDisplayState.Current.Format(line.Total,cart.CurrencyCode)));
        CartTotal = "合计 " + CurrencyDisplayState.Current.Format(cart.Total,cart.CurrencyCode);
        CartMessage = cart.Items.Count == 0 ? "购物车为空。" : cart.CouponProblem ?? "";
        customers.TrySetBasketCount(scope,shopId,cart.Items.Sum(line=>line.Quantity));
    }
    [RelayCommand] private Task IncreaseCartAsync(ShopCustomerCartItem item) => ChangeCartAsync(item,1);
    [RelayCommand] private Task DecreaseCartAsync(ShopCustomerCartItem item) => item?.Line.Quantity > 1 ? ChangeCartAsync(item,-1) : Task.CompletedTask;
    [RelayCommand] private Task RemoveCartAsync(ShopCustomerCartItem item) => ChangeCartAsync(item,0);
    private async Task ChangeCartAsync(ShopCustomerCartItem item,int delta)
    {
        if (!_active || IsCartWorking || _cart is null || item is null || !CartItems.Any(row=>ReferenceEquals(row,item))) return;
        var scope = _loadedCustomer; var shop = _loadedShop; var version = _version; var ct = _request.Token;
        bool Current() => _active && version == _version && !ct.IsCancellationRequested && customers.IsCurrent(scope) && Equals(shop,shops.CurrentShop);
        if (!scope.IsAuthenticated || !Current()) return;
        IsCartWorking = true; CartMessage = "";
        try
        {
            var change = new StoreCartChange(item.Line.ProductId, delta == 0 ? 0 : checked(item.Line.Quantity+delta),_cart.Revision) {
                BundleId=item.Line.BundleId,AttributeValueIds=item.Line.AttributeValueIds };
            var cart = await commerce.ChangeStoreCartAsync(shop.Id,change,ct);
            if (Current()) ShowCart(cart,scope,shop.Id);
        }
        catch (OperationCanceledException) when (!Current()) { }
        catch (Exception)
        {
            if (Current())
            {
                // An ambiguous failure or revision conflict requires a fresh cart before another edit.
                _cart = null; CartItems.Clear(); CartTotal = "";
                CartMessage = "修改未确认，请刷新本店购物车后重试。";
            }
        }
        finally { if (Current()) IsCartWorking = false; }
    }
    private static string LocalExpiry(DateTime utc) => "有效期至 " + DateTime.SpecifyKind(utc, DateTimeKind.Utc).ToLocalTime().ToString("yyyy-MM-dd HH:mm");
    private static string CouponStatus(string status, DateTime expires) => status.ToLowerInvariant() switch {
        "used" => "已使用", "expired" => "已过期", "unavailable" => "暂不可用",
        _ => expires <= DateTime.UtcNow ? "已过期" : "可用" };
    private static ShopCustomerCouponUse[] CouponHistory(StoreCouponUse[] rows) => rows.Select(row => new ShopCustomerCouponUse(
        row.OrderNumber, "抵扣 " + CurrencyDisplayState.Current.Format(row.Discount, "CNY"),
        "使用于 " + LocalTime(row.UsedOnUtc), row.RestoredOnUtc is { } restored ? "已退回 · " + LocalTime(restored) : "")).ToArray();
    private static string LocalTime(DateTime utc) => DateTime.SpecifyKind(utc, DateTimeKind.Utc).ToLocalTime().ToString("yyyy-MM-dd HH:mm");
}
