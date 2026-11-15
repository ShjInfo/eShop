namespace eShop.ClientApp.Views;

public partial class ShopProductReviewsView : ContentPageBase, IQueryAttributable
{
    private readonly ShopProductReviewsViewModel _viewModel;
    private bool _wrapped;

    public ShopProductReviewsView(ShopProductReviewsViewModel viewModel)
    {
        _viewModel = viewModel;
        BindingContext = viewModel;
        InitializeComponent();
    }

    public void ApplyQueryAttributes(IDictionary<string, object> query)
    {
        _viewModel.ApplyQueryAttributes(query);
        if (_wrapped || !_viewModel.IsManagement) return;
        AdminNavigationHost.WrapChild(this, "shop-product-reviews");
        _wrapped = true;
    }

    protected override void OnDisappearing()
    {
        _viewModel.Stop();
        base.OnDisappearing();
    }

    private async void OnReplyClicked(object sender, EventArgs e)
    {
        if (sender is Button { BindingContext: eShop.StoreCommerce.StoreProductReview review } && _viewModel.BeginReply(review))
            await ReviewScroll.ScrollToAsync(ReplyEditor, ScrollToPosition.Start, true);
    }

    private async void OnDeleteReplyClicked(object sender, EventArgs e)
    {
        if (sender is Button { BindingContext: eShop.StoreCommerce.StoreProductReview review })
            await _viewModel.DeleteReplyAsync(review);
    }

    private async void OnPageSizeChanged(object sender, EventArgs e)
    {
        if (sender is not Picker picker || picker.SelectedIndex < 0) return;
        await _viewModel.ChangePageSizeAsync(picker.SelectedIndex);
        if (picker.SelectedIndex != _viewModel.PageSizeIndex)
            picker.SelectedIndex = _viewModel.PageSizeIndex;
    }
}
