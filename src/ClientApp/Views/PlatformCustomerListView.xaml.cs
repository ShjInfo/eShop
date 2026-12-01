using CommunityToolkit.Maui.Core;
using CommunityToolkit.Maui.Views;

namespace eShop.ClientApp.Views;

public partial class PlatformCustomerListView : ContentPageBase
{
    private Expander _expandedCustomer;
    private bool _passwordResetDialogOpen;
    private bool _roleDialogOpen;
    private readonly eShop.ClientApp.Services.Identity.CustomerContext _customers;
    private async void OnEditCustomerRolesClicked(object sender,EventArgs e)
    {
        if(_roleDialogOpen||sender is not Button{BindingContext:PlatformCustomerRowViewModel row})return;
        _roleDialogOpen=true;
        try
        {
            if(await CustomerRoleEditorDialog.ShowAsync(this,row,_customers))
                await Shell.Current.GoToAsync("CommunityCaptainWorkspace?section="+Uri.EscapeDataString("辖区与任命")+"&mode=appointments&candidate="+Uri.EscapeDataString(row.Username));
        }
        finally{_roleDialogOpen=false;}
    }
    private async void OnResetCustomerPasswordClicked(object sender,EventArgs e)
    {
        if(_passwordResetDialogOpen||sender is not Button{BindingContext:PlatformCustomerRowViewModel row}||!row.CanResetPassword)return;
        _passwordResetDialogOpen=true;
        try
        {
            var authorization=await PasswordResetAuthorizationDialog.ShowAsync(this,row.Username);
            if(authorization is null)return;
            var result=await row.ResetPasswordAsync(authorization);
            if(result is null)return;
            var copy=await DisplayAlertAsync("密码复位码（仅显示一次）",
                $"客户：{row.Username}\n复位码：{result.ResetCode}\n有效期至：{result.ExpiresOnUtc.ToLocalTime():yyyy-MM-dd HH:mm}\n\n请核实客户身份后交付。客户在登录页选择“使用复位码设置新密码”，设置成功后重新登录。",
                "复制复位码","关闭");
            if(copy)await Clipboard.Default.SetTextAsync(result.ResetCode);
        }
        finally{_passwordResetDialogOpen=false;}
    }
    public PlatformCustomerListView(PlatformCustomerListViewModel viewModel,eShop.ClientApp.Services.Identity.CustomerContext customers)
    {
        _customers=customers;
        BindingContext = viewModel;
        InitializeComponent();
        AdminNavigationHost.WrapChild(this, "customers");
        viewModel.Customers.CollectionChanged+=(_,_)=>_expandedCustomer=null;
    }

    private void OnToggleCustomerClicked(object sender,EventArgs e)
    {
        if(sender is Button{CommandParameter:Expander expander})expander.IsExpanded=!expander.IsExpanded;
    }

    private void OnCustomerExpandedChanged(object sender,ExpandedChangedEventArgs e)
    {
        if(sender is not Expander expander)return;
        if(e.IsExpanded)
        {
            if(_expandedCustomer is {} previous&&previous!=expander)previous.IsExpanded=false;
            _expandedCustomer=expander;
        }
        else if(_expandedCustomer==expander)_expandedCustomer=null;
    }

    protected override void OnDisappearing()
    {
        if(!_passwordResetDialogOpen&&!_roleDialogOpen)(BindingContext as PlatformCustomerListViewModel)?.Stop();
        base.OnDisappearing();
    }
    protected override void OnAppearing()
    {
        // Returning from password confirmation must retain the selected row and its lifetime.
        if(!_passwordResetDialogOpen&&!_roleDialogOpen)base.OnAppearing();
    }
}
