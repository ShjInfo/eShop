namespace eShop.ClientApp.Views;

public partial class ShopApplicationReviewView : ContentPageBase
{
    private readonly eShop.ClientApp.Services.Shops.IShopApplicationService _service;
    private bool _locationMapOpen;
    public ShopApplicationReviewView(ShopApplicationReviewViewModel viewModel, eShop.ClientApp.Services.Shops.IShopApplicationService service)
    {
        _service = service;
        BindingContext = viewModel;
        InitializeComponent();
        AdminNavigationHost.WrapChild(this, "applications", true);
    }

    private async void OnViewImageClicked(object sender, EventArgs e)
    {
        if (sender is Button button && (BindingContext as ShopApplicationReviewViewModel)?.SelectedApplication is { } application)
            await ShopApplicationImageViewer.OpenAsync(this,_service,application.Id,button);
    }
    private async void OnViewLocationClicked(object sender,EventArgs e)
    {
        if(_locationMapOpen||BindingContext is not ShopApplicationReviewViewModel vm||!vm.CanViewLocation)return;
        var applicationId=vm.SelectedApplication.Id;var editable=vm.CanEditLocation;
        _locationMapOpen=true;vm.IsLocationMapOpen=true;
        try
        {
            var picker=new ShopLocationPickerView(vm.LocationMapUrl,editable,"地图需要联网；返回审核页填写说明并保存，全部审核问题确认完整后再统一发送一封汇总私信。");
            await Navigation.PushModalAsync(picker);
            var result=await picker.Selection;
            if(editable&&result is {} point&&vm.SelectedApplication?.Id==applicationId)
            {
                vm.LocationLatitude=point.Latitude;vm.LocationLongitude=point.Longitude;
                vm.Message="已选新位置，尚未保存。请填写修改说明，再点击“保存位置并归入审核汇总”。";
            }
        }
        catch(Exception){vm.ErrorMessage="地图打开失败，请检查网络后重试。";}
        finally{_locationMapOpen=false;vm.IsLocationMapOpen=false;}
    }
    private async void OnViewAgreementArchiveClicked(object sender,EventArgs e)
    {
        if (sender is Button button && (BindingContext as ShopApplicationReviewViewModel)?.SelectedApplication is { } application)
            await ShopAgreementArchiveViewer.OpenAsync(this,_service,application.Id,button);
    }

    private async void OnSelectReferenceClicked(object sender,EventArgs e)
    {
        if(sender is not Button {CommandParameter:string kind}||BindingContext is not ShopApplicationReviewViewModel vm||!vm.CanEditReview||vm.IsReferencePickerOpen)return;
        var applicationId=vm.SelectedApplication.Id;
        var (options,title)=kind switch
        {
            "category"=>(vm.ReviewOptions.Categories,"选择店铺分类"),
            "storage"=>(vm.ReviewOptions.Storages,"选择仓储"),
            _=>throw new InvalidOperationException("未知的选择项")
        };
        vm.OpenReferencePicker();
        try
        {
            var picker=new ShopCategorySelectionView(options,choice=>
            {
                if(vm.SelectedApplication?.Id==applicationId)vm.SelectReference(kind,choice);
            },title,"输入名称或地址关键词搜索","清除选择");
            picker.Disappearing+=(_,_)=>vm.CloseReferencePicker();
            await Navigation.PushModalAsync(picker);
        }
        catch(Exception){vm.CloseReferencePicker();vm.ErrorMessage="选择页面打开失败，请重试。";}
    }

    protected override void OnDisappearing()
    {
        if(!_locationMapOpen&&BindingContext is ShopApplicationReviewViewModel vm&&!vm.IsReviewMessageOpen&&!vm.IsReferencePickerOpen)vm.Stop();
        base.OnDisappearing();
    }
}
