namespace eShop.ClientApp.Views;

public partial class CatalogItemView
{
    public CatalogItemView(CatalogItemViewModel viewModel)
    {
        BindingContext = viewModel;
        InitializeComponent();
    }

    private void OnDetailsSizeChanged(object sender, EventArgs e)
    {
        if (ProductPicture is null || DetailsScroll.Width <= 0 || DetailsScroll.Height <= 0)
            return;

        // Match the content grid's 16-DIP padding on both sides.
        var contentWidth = Math.Max(1, DetailsScroll.Width - 32);
        var pictureSize = Math.Min(contentWidth, Math.Clamp(DetailsScroll.Height * 0.6, 120, 500));
        ProductPicture.WidthRequest = pictureSize;
        ProductPicture.HeightRequest = pictureSize;
    }
}
