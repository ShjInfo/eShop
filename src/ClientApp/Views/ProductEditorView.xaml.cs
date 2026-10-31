namespace eShop.ClientApp.Views;

public partial class ProductEditorView
{
    public ProductEditorView(ProductEditorViewModel viewModel)
    {
        BindingContext = viewModel;
        InitializeComponent();
    }
}
