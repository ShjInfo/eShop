using eShop.ClientApp.Services.Shops;
namespace eShop.ClientApp.Views;

public partial class ShopProductMetadataView:ContentPageBase,IQueryAttributable
{
    private bool _wrapped;
    private AdminNavigationHost _navigationHost;
    public ShopProductMetadataView(ShopProductMetadataViewModel vm){BindingContext=vm;InitializeComponent();}
    public void ApplyQueryAttributes(IDictionary<string,object> query)
    {
        if(BindingContext is not ShopProductMetadataViewModel vm)return;
        vm.ApplyQueryAttributes(query);
        if(!_wrapped){AdminNavigationHost.WrapChild(this,vm.Section);_navigationHost=(AdminNavigationHost)Content;_wrapped=true;}
        else _navigationHost.UpdateCurrentSection(vm.Section);
    }
    protected override void OnDisappearing(){(BindingContext as ShopProductMetadataViewModel)?.Stop();base.OnDisappearing();}
    private void OnPlatformCategoryToggleClicked(object sender,EventArgs e)
    {if(BindingContext is ShopProductMetadataViewModel vm&&sender is Button {BindingContext:PlatformCategoryTreeRow row})vm.TogglePlatformCategoryCommand.Execute(row);}
    private void OnPlatformCategorySelectClicked(object sender,EventArgs e)
    {if(BindingContext is ShopProductMetadataViewModel vm&&sender is Button {BindingContext:PlatformCategoryTreeRow row})vm.SelectPlatformCategoryCommand.Execute(row);}
    private void OnPlatformCategoryTapped(object sender,TappedEventArgs e)
    {if(BindingContext is ShopProductMetadataViewModel vm&&sender is Element {BindingContext:PlatformCategoryTreeRow row})vm.SelectPlatformCategoryCommand.Execute(row);}
    private void OnCategoryToggleClicked(object sender,EventArgs e)
    {if(BindingContext is ShopProductMetadataViewModel vm&&sender is Button {BindingContext:ShopCategoryTreeRow row})vm.ToggleCategoryCommand.Execute(row);}
    private void OnCategoryAddChildClicked(object sender,EventArgs e)
    {if(BindingContext is ShopProductMetadataViewModel vm&&sender is Button {BindingContext:ShopCategoryTreeRow row})vm.AddChildCommand.Execute(row.Category);}
    private void OnCategoryEditClicked(object sender,EventArgs e)
    {if(BindingContext is ShopProductMetadataViewModel vm&&sender is Button {BindingContext:ShopCategoryTreeRow row})vm.EditCommand.Execute(row.Category);}
    private async void OnCategoryDeleteClicked(object sender,EventArgs e)
    {if(BindingContext is ShopProductMetadataViewModel vm&&sender is Button {BindingContext:ShopCategoryTreeRow row})await vm.DeleteCommand.ExecuteAsync(row.Category);}
    private void OnEditClicked(object sender,EventArgs e)
    {
        if(BindingContext is ShopProductMetadataViewModel vm&&sender is Button {BindingContext:ShopMetadataFacet item})vm.EditCommand.Execute(item);
    }
    private async void OnDeleteClicked(object sender,EventArgs e)
    {
        if(BindingContext is ShopProductMetadataViewModel vm&&sender is Button {BindingContext:ShopMetadataFacet item})await vm.DeleteCommand.ExecuteAsync(item);
    }
    private async void OnShopChanged(object sender,EventArgs e)
    {
        if(BindingContext is ShopProductMetadataViewModel {IsWorking:false} vm
            &&sender is Picker {SelectedItem:ShopDirectoryEntry shop}&&vm.CurrentShop?.Id!=shop.Id)
            await vm.SelectShopAsync(shop);
    }
}
