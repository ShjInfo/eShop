using eShop.Bundles;
using eShop.ClientApp.Services.Shops;

namespace eShop.ClientApp.Views;

public partial class ShopBundlesView : ContentPageBase, IQueryAttributable
{
    private readonly ShopBundlesViewModel _viewModel;
    private bool _wrapped;

    public ShopBundlesView(ShopBundlesViewModel viewModel)
    {
        _viewModel = viewModel;
        BindingContext = viewModel;
        InitializeComponent();
    }

    public void ApplyQueryAttributes(IDictionary<string, object> query)
    {
        _viewModel.ApplyQueryAttributes(query);
        if (_wrapped) return;
        AdminNavigationHost.WrapChild(this,
            query.TryGetValue("section", out var section) && section?.ToString() == "shop-promotion-bundles"
                ? "shop-promotion-bundles" : "shop-bundles");
        _wrapped = true;
    }

    protected override void OnDisappearing()
    {
        _viewModel.Stop();
        base.OnDisappearing();
    }

    private async void OnEditClicked(object sender, EventArgs e)
    {
        if (sender is Button { BindingContext: ShopBundle bundle }) await _viewModel.EditCommand.ExecuteAsync(bundle);
    }

    private async void OnDeleteClicked(object sender, EventArgs e)
    {
        if (sender is Button { BindingContext: ShopBundle bundle }) await _viewModel.DeleteAsync(bundle);
    }

    private void OnAddProductClicked(object sender, EventArgs e)
    {
        if (sender is Button { BindingContext: ShopProduct product }) _viewModel.AddProduct(product);
    }

    private void OnRemoveProductClicked(object sender, EventArgs e)
    {
        if (sender is Button { BindingContext: BundleLineDraft line }) _viewModel.RemoveProduct(line);
    }
}
