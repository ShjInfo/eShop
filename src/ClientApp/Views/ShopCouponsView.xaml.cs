using eShop.Coupons;

namespace eShop.ClientApp.Views;

public partial class ShopCouponsView : ContentPageBase, IQueryAttributable
{
    private readonly ShopCouponsViewModel _viewModel;
    private bool _wrapped;

    public ShopCouponsView(ShopCouponsViewModel viewModel)
    {
        _viewModel = viewModel;
        BindingContext = viewModel;
        InitializeComponent();
    }

    public void ApplyQueryAttributes(IDictionary<string, object> query)
    {
        _viewModel.ApplyQueryAttributes(query);
        if (_wrapped) return;
        AdminNavigationHost.WrapChild(this, "shop-coupons");
        _wrapped = true;
    }

    protected override void OnDisappearing()
    {
        _viewModel.Stop();
        base.OnDisappearing();
    }

    private void OnEditClicked(object sender, EventArgs e)
    {
        if (sender is Button { BindingContext: ShopCoupon coupon }) _viewModel.EditCommand.Execute(coupon);
    }

    private async void OnDeleteClicked(object sender, EventArgs e)
    {
        if (sender is Button { BindingContext: ShopCoupon coupon }) await _viewModel.DeleteAsync(coupon);
    }
}
