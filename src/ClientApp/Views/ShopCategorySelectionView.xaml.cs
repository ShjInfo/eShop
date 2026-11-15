using eShop.ClientApp.Models.Shops;

namespace eShop.ClientApp.Views;

public partial class ShopCategorySelectionView : ContentPage
{
    private readonly Action<ApplicationCategoryOption> _select;
    private bool _closing;
    public ShopCategorySelectionView(IEnumerable<ApplicationCategoryOption> categories, Action<ApplicationCategoryOption> select,string title="选择店铺分类",string placeholder="输入分类名称或编号搜索",string clearText="不选择分类")
    {
        _select = select;
        InitializeComponent();
        var vm = new ShopCategorySelectionViewModel(categories,title,placeholder,clearText);
        vm.PropertyChanged += async (_, e) =>
        {
            if (e.PropertyName == nameof(vm.VisibleCategories)) await CategoryScroll.ScrollToAsync(0,0,false);
        };
        BindingContext = vm;
    }
    private async Task CloseAsync(bool apply, ApplicationCategoryOption category = null)
    {
        if (_closing) return;
        _closing = true;
        await Navigation.PopModalAsync();
        if (apply) _select(category);
    }
    private async void OnCategoryClicked(object sender, EventArgs e)
    {
        if (sender is Button { CommandParameter: ApplicationCategoryOption category }) await CloseAsync(true,category);
    }
    private async void OnCancelClicked(object sender, EventArgs e) => await CloseAsync(false);
    private async void OnClearClicked(object sender, EventArgs e) => await CloseAsync(true);
}
