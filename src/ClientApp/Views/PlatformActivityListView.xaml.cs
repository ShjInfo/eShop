using CommunityToolkit.Maui.Core;
using CommunityToolkit.Maui.Views;

namespace eShop.ClientApp.Views;

public partial class PlatformActivityListView:ContentPageBase
{
    private Expander _expandedActivity;
    public PlatformActivityListView(PlatformActivityListViewModel viewModel)
    {
        BindingContext=viewModel;InitializeComponent();AdminNavigationHost.WrapChild(this,"activities");
        viewModel.Activities.CollectionChanged+=(_,_)=>_expandedActivity=null;
    }
    private void OnToggleActivityClicked(object sender,EventArgs e)
    {
        if(sender is Button{CommandParameter:Expander expander})expander.IsExpanded=!expander.IsExpanded;
    }
    private void OnActivityExpandedChanged(object sender,ExpandedChangedEventArgs e)
    {
        if(sender is not Expander expander)return;
        if(e.IsExpanded)
        {
            if(_expandedActivity is {} previous&&previous!=expander)previous.IsExpanded=false;
            _expandedActivity=expander;
        }
        else if(_expandedActivity==expander)_expandedActivity=null;
    }
    protected override void OnDisappearing()
    {
        (BindingContext as PlatformActivityListViewModel)?.Stop();base.OnDisappearing();
    }
}
