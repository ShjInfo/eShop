using eShop.CurrencyDisplay;
namespace eShop.ClientApp.Views;

public partial class CurrencySettingsView:ContentPageBase,IQueryAttributable
{
    private bool _wrapped;
    public CurrencySettingsView(CurrencySettingsViewModel vm){BindingContext=vm;InitializeComponent();}
    public void ApplyQueryAttributes(IDictionary<string,object> query)
    {
        if(BindingContext is not CurrencySettingsViewModel vm)return;vm.ApplyQueryAttributes(query);
        if(!_wrapped){AdminNavigationHost.WrapChild(this,vm.IsPlatform?"currencies":"shop-currency");_wrapped=true;}
    }
    private async void OnCurrencyChanged(object sender,EventArgs e)
    {if(BindingContext is CurrencySettingsViewModel vm&&sender is Picker {SelectedItem:DisplayCurrency currency})await vm.SelectCurrencyAsync(currency);}
    private void OnRemoveCurrencyClicked(object sender,EventArgs e)
    {if(BindingContext is CurrencySettingsViewModel vm&&sender is Button {BindingContext:CurrencyEditorRow row})vm.RemoveCurrencyCommand.Execute(row);}
    protected override void OnDisappearing(){(BindingContext as CurrencySettingsViewModel)?.Stop();base.OnDisappearing();}
}
