using CommunityToolkit.Maui.Core;
using CommunityToolkit.Maui.Views;

namespace eShop.ClientApp.Views;

public partial class PlatformLogListView:ContentPageBase
{
    private Expander _expandedLog;
    public PlatformLogListView(PlatformLogListViewModel viewModel)
    {
        BindingContext=viewModel;InitializeComponent();AdminNavigationHost.WrapChild(this,"logs");
        viewModel.Logs.CollectionChanged+=(_,_)=>_expandedLog=null;
    }
    private void OnToggleLogClicked(object sender,EventArgs e)
    {
        if(sender is Button{CommandParameter:Expander expander})expander.IsExpanded=!expander.IsExpanded;
    }
    private void OnLogExpandedChanged(object sender,ExpandedChangedEventArgs e)
    {
        if(sender is not Expander expander)return;
        if(e.IsExpanded)
        {
            if(_expandedLog is {} previous&&previous!=expander)previous.IsExpanded=false;
            _expandedLog=expander;
        }
        else if(_expandedLog==expander)_expandedLog=null;
    }
    protected override void OnDisappearing()
    {
        (BindingContext as PlatformLogListViewModel)?.Stop();base.OnDisappearing();
    }
}
