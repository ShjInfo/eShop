namespace eShop.ClientApp.Views;

public partial class MapView
{
    private CatalogViewModel _customerHeader;

    private void ConfigureCustomerHeader(CatalogViewModel customerHeader)
    {
        _customerHeader = customerHeader;
        Title = string.Empty;
        Shell.SetNavBarHasShadow(this, false);
        SetDynamicResource(Shell.BackgroundColorProperty, "CatalogBackgroundColor");
        var header = Shell.GetTitleView(this) as CustomerHeaderView ?? new CustomerHeaderView();
        header.BindingContext = customerHeader;
        Shell.SetTitleView(this, header);
    }

    private async Task RefreshCustomerHeaderAsync()
    {
        if (_customerHeader.HasStartupHeader) return;
        try
        {
            await _customerHeader.RefreshHeaderAsync(forceSessionRefresh: false, showConnection: false);
        }
        catch (Exception error)
        {
            System.Diagnostics.Debug.WriteLine($"[Map] Customer header unavailable: {error.GetType().Name}");
        }
    }
}
