using eShop.ClientApp.Services.Shops;
using eShop.StoreCommerce;

namespace eShop.ClientApp.Views;

public partial class ShopAttributeDefinitionsView : ContentPageBase, IQueryAttributable
{
    private readonly ShopAttributeDefinitionsViewModel _viewModel;
    private bool _wrapped;

    public ShopAttributeDefinitionsView(ShopAttributeDefinitionsViewModel viewModel)
    {
        _viewModel = viewModel;
        BindingContext = viewModel;
        InitializeComponent();
    }

    public void ApplyQueryAttributes(IDictionary<string, object> query)
    {
        _viewModel.ApplyQueryAttributes(query);
        if (_wrapped) return;
        AdminNavigationHost.WrapChild(this, "shop-product-attributes");
        _wrapped = true;
    }

    protected override void OnDisappearing()
    {
        _viewModel.Stop();
        base.OnDisappearing();
    }

    private async void OnShopClicked(object sender, EventArgs e)
    {
        if (sender is Button { BindingContext: ShopDirectoryEntry shop }) await _viewModel.SelectShopAsync(shop);
    }

    private async void OnEditClicked(object sender, EventArgs e)
    {
        if (sender is not Button { BindingContext: StoreAttributeDefinition item }) return;
        _viewModel.Edit(item);
        if (_viewModel.IsEditing) await AttributeScroll.ScrollToAsync(AttributeEditor, ScrollToPosition.Start, true);
    }

    private async void OnDeleteClicked(object sender, EventArgs e)
    {
        if (sender is Button { BindingContext: StoreAttributeDefinition item }) await _viewModel.DeleteAsync(item);
    }
}
