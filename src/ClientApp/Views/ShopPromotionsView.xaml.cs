using eShop.ClientApp.Services.Shops;

namespace eShop.ClientApp.Views;

public partial class ShopPromotionsView : ContentPageBase, IQueryAttributable
{
    private readonly ShopPromotionsViewModel _viewModel;
    private bool _wrapped;
    public ShopPromotionsView(ShopPromotionsViewModel viewModel)
    {
        BindingContext = _viewModel = viewModel;
        InitializeComponent();
    }
    public void ApplyQueryAttributes(IDictionary<string, object> query)
    {
        _viewModel.ApplyQueryAttributes(query);
        if (_wrapped) return;
        AdminNavigationHost.WrapChild(this, _viewModel.Section);
        _wrapped = true;
    }
    protected override void OnDisappearing() { _viewModel.Stop(); base.OnDisappearing(); }
    private void OnEditClicked(object sender, EventArgs e)
    { if (sender is Button { BindingContext: ShopProduct product }) _viewModel.EditCommand.Execute(product); }
    private void OnRemoveTierClicked(object sender, EventArgs e)
    { if (sender is Button { BindingContext: ProductQuantityPriceDraft tier }) _viewModel.RemoveTierCommand.Execute(tier); }
}
