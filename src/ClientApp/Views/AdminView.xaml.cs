namespace eShop.ClientApp.Views;

public partial class AdminView : ContentPageBase, IQueryAttributable
{
    private readonly AdminNavigationViewModel _navigation=AdminNavigationHost.CreateNavigation();
    public AdminView()
    {
        InitializeComponent();BindingContext=_navigation;
        var editor = Content;
        Content = null;
        Content = new AdminNavigationHost(this, editor, _navigation,
            key => AdminNavigationHost.NavigateAsync(_navigation, key));
    }

    public void ApplyQueryAttributes(IDictionary<string, object> query)
    {
        ConfigureAccess();
        if (query.TryGetValue("section", out var section) && section is string key)
            _navigation.SetCurrentSection(key);
    }

    protected override void OnAppearing()
    {
        base.OnAppearing();
        ConfigureAccess();
        _navigation.SetViewport(Width);
    }

    private void ConfigureAccess()
    {
        _navigation.RestoreGroupExpansion();
        var shell = Shell.Current as AppShell;
        _navigation.ConfigureAccess(shell?.IsPlatformAdmin == true, shell?.IsShopAdmin == true, shell?.ShopStaffOnly == true);
    }

    private Task SaveAsync(string title, string name)
        => DisplayAlertAsync(title, $"已准备保存：{name}", "确定");

    private async void OnSaveCheckoutClicked(object sender, EventArgs e)
        => await SaveAsync("结算属性", CheckoutNameEntry.Text ?? "未命名");

    private void OnProductAttributeKindChanged(object sender, EventArgs e)
    {
        if (ProductAttributeValueEntry is null || ProductAttributeBooleanEditor is null) return;
        var kind = ProductAttributeKindPicker.SelectedIndex;
        ProductAttributeValueEntry.IsVisible = kind != 2;
        ProductAttributeBooleanEditor.IsVisible = kind == 2;
        ProductAttributeValueEntry.Keyboard = kind == 1 ? Keyboard.Numeric : Keyboard.Default;
        ProductAttributeValueEntry.Placeholder = kind == 1 ? "数字值" : "枚举选项，例如红色；蓝色";
    }

    private async void OnSaveProductAttributeClicked(object sender, EventArgs e)
    {
        var name = $"{ProductAttributeNameEntry.Text ?? "未命名"}（{ProductAttributeKindPicker.SelectedItem}）";
        if (ProductAttributeKindPicker.SelectedIndex == 0)
        {
            var options = (ProductAttributeValueEntry.Text ?? "").Split('；', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);
            if (options.Length == 0)
            {
                await DisplayAlertAsync("商品属性", "请填写至少一个枚举选项。", "确定");
                return;
            }
            name += "\n" + string.Join("\n", options);
        }
        await SaveAsync("商品属性", name);
    }

    private async void OnSaveCombinationClicked(object sender, EventArgs e)
        => await SaveAsync("属性组合", CombinationNameEntry.Text ?? "未命名");
}
