using eShop.StoreCommerce;
using eShop.Chat;
using eShop.ClientApp.Services.Settings;
using eShop.ClientApp.Services.Identity;
using Microsoft.Extensions.DependencyInjection;

namespace eShop.ClientApp.Views;
public partial class StoreCheckoutView:ContentPageBase
{
    private readonly eShop.ClientApp.Services.Shops.ShopRegistrationService _shops;
    private readonly StoreCheckoutViewModel _model;
    private readonly Func<Uri,Task<bool>> _openOrderPortal;
    private readonly Func<Task<string>> _askRentalOrder;
    private readonly Func<Task<string>> _askMerchantRepairOrder;
    private readonly CustomerContext _witnessCustomers;
    private BarcodeScannerView _pickupScanner;
    private Func<string,Task> _scanResult;
    public StoreCheckoutView(StoreCheckoutViewModel viewModel,eShop.ClientApp.Services.Shops.ShopRegistrationService shops, CustomerContext customers = null)
        : this(viewModel,shops,uri=>Browser.Default.OpenAsync(uri,BrowserLaunchMode.SystemPreferred),null,customers) { }

    internal StoreCheckoutView(StoreCheckoutViewModel viewModel,eShop.ClientApp.Services.Shops.ShopRegistrationService shops,
        Func<Uri,Task<bool>> openOrderPortal,Func<Task<string>> askRentalOrder,CustomerContext witnessCustomers=null,
        Func<Task<string>> askMerchantRepairOrder=null)
    {
        _shops=shops;
        _model=viewModel;
        _openOrderPortal=openOrderPortal;
        _askRentalOrder=askRentalOrder??(()=>DisplayPromptAsync("查找隔离租赁订单","输入本店租赁订单的交易编号。"));
        _askMerchantRepairOrder=askMerchantRepairOrder??(()=>DisplayPromptAsync("维修订单与见证","请输入本店维修订单的交易编号。"));
        _witnessCustomers=witnessCustomers;
        BindingContext=viewModel;
        InitializeComponent();
        RentalOrderWitness.IsVisible=LocalBackendEndpoints.RentalOrderPortalEnabled;
        TaskPageNavigation.Attach(this,mayLeave:()=>
        {
            if (viewModel.IsWorking) throw new InvalidOperationException("结算操作正在处理，请核对处理结果后再返回。");
            return Task.FromResult(true);
        });
        SizeChanged+=(_,_)=>ArrangeCheckout();
        UpdateCheckoutSection();
    }

    protected override void OnAppearing()
    {
        _model.PropertyChanged-=OnCheckoutStateChanged;
        _model.PropertyChanged+=OnCheckoutStateChanged;
        UpdateCheckoutSection();
        base.OnAppearing();
    }
    private void OnCheckoutStateChanged(object sender,System.ComponentModel.PropertyChangedEventArgs e)
    {
        if(e.PropertyName is nameof(_model.HasShop) or nameof(_model.IsOrdersMode))UpdateCheckoutSection();
    }
    private void ArrangeCheckout()
    {
        var wide=Width>=900;
        CheckoutColumns.ColumnDefinitions=wide?[new(new GridLength(1.35,GridUnitType.Star)),new(GridLength.Star)]:[new(GridLength.Star)];
        Grid.SetColumn(CheckoutSide,wide?1:0);Grid.SetRow(CheckoutSide,wide?0:1);
    }
    private void UpdateCheckoutSection()
    {
        CheckoutColumns.IsVisible=_model.HasShop&&!_model.IsOrdersMode;
        OrdersPane.IsVisible=_model.HasShop&&_model.IsOrdersMode;
    }
    private static void ToggleCheckoutSection(VerticalStackLayout panel,object sender,string caption)
    {panel.IsVisible=!panel.IsVisible;if(sender is Button button)button.Text=caption+(panel.IsVisible?" ▴":" ▾");}
    private void OnToggleBundles(object sender,EventArgs e)=>ToggleCheckoutSection(BundleChoices,sender,"组合商品");
    private void OnToggleBenefits(object sender,EventArgs e)=>ToggleCheckoutSection(BenefitsPanel,sender,"优惠与券包");
    private void OnToggleOwnerTools(object sender,EventArgs e)=>ToggleCheckoutSection(OwnerTools,sender,"店主工具");
    private void OnToggleOrderItems(object sender,EventArgs e)
    {
        if(sender is not Button button||button.Parent is not VerticalStackLayout parent)return;
        if(parent.Children.OfType<VerticalStackLayout>().FirstOrDefault(v=>v.AutomationId=="StoreOrderItems") is {} items)
            ToggleCheckoutSection(items,sender,"商品明细");
    }

    private async void OnManageTasksClicked(object sender,EventArgs e)
    {
        if(BindingContext is StoreCheckoutViewModel {CurrentShop: {CanManage:true} shop})
            await Navigation.PushModalAsync(new TaskCouponManagementPage(_shops,shop.Id));
    }

    protected virtual Task OpenRepeatPurchaseAsync(int shopId, Guid orderId) =>
        Shell.Current.GoToAsync($"RepeatPurchase?shopId={shopId}&orderId={orderId:D}");

    private async void OnRepeatPurchase(object sender, EventArgs e)
    {
        if (_model.CurrentShop is { } shop && sender is Button { BindingContext: StoreOrder { CanRepeatPurchase: true } order })
            await OpenRepeatPurchaseAsync(shop.Id, order.RequestId);
    }

    private async void OnOpenPickupSchedule(object sender, EventArgs e)
    {
        if (_witnessCustomers is not { } customers || _model.CurrentShop is not { } shop ||
            sender is not Button { BindingContext: StoreOrder { CanViewPickupSchedule: true } order }) return;
        var scope = customers.Current.Scope;
        try
        {
            var current = await _shops.GetTradeReminderOrderAsync(shop.Id, order.RequestId, CancellationToken.None);
            if (customers.IsCurrent(scope) && _model.CurrentShop?.Id == shop.Id)
                await Navigation.PushAsync(new TradeReminderOrderPage(current, shop.Id, customers, scope, _shops));
        }
        catch (Exception)
        {
            if (customers.IsCurrent(scope) && _model.CurrentShop?.Id == shop.Id)
                await DisplayAlertAsync("自提时段", "暂时无法读取本单自提时段，请刷新订单后重试。", "确定");
        }
    }

    private async void OnOpenFulfillment(object sender, EventArgs e)
    {
        if (_model.CurrentShop is { } shop && sender is Button { BindingContext: eShop.StoreCommerce.StoreOrder order } && order.HasFulfillment)
            await Navigation.PushAsync(new ServiceFulfillmentPage(_shops, shop.Id, order.RequestId));
    }

    private async void OnOpenBuyerAfterSale(object sender,EventArgs e)
    {
        if (_model.CurrentShop is { } shop && sender is Button { BindingContext: StoreOrder { HasAfterSale: true } order })
            await Navigation.PushAsync(new OrderAfterSalePage(_shops,shop.Id,order.RequestId,OrderAfterSaleRole.Buyer));
    }

    private async void OnOpenRepairWitness(object sender,EventArgs e)
    {
        if (_model.CurrentShop is not { } shop || sender is not Button { BindingContext: StoreOrder {CanOpenRepairWitness:true} order }) return;
        await OpenNativeWitnessAsync(shop.Id,order.RequestId,false,false);
    }

    private async void OnOpenRentalWitness(object sender,EventArgs e)
    {
        if (!LocalBackendEndpoints.RentalOrderPortalEnabled || _model.CurrentShop is not { } shop) return;
        var identifier=await _askRentalOrder();
        if (identifier is null || _model.CurrentShop?.Id!=shop.Id) return;
        if (Guid.TryParse(identifier,out var order) && order!=Guid.Empty)
            await OpenNativeWitnessAsync(shop.Id,order,true,false);
        else await DisplayAlertAsync("订单编号有误","请核对交易编号。","知道了");
    }

    private async void OnOpenMerchantWitness(object sender,EventArgs e)
    {
        if(_model.CurrentShop is not {CanManage:true} shop)return;
        var key=await _askMerchantRepairOrder();
        if(key is null||_model.CurrentShop?.Id!=shop.Id)return;
        if(Guid.TryParse(key,out var order)&&order!=Guid.Empty)await OpenNativeWitnessAsync(shop.Id,order,false,true);
        else await DisplayAlertAsync("订单编号有误","请核对交易编号。","知道了");
    }

    private Task OpenNativeWitnessAsync(int shop,Guid order,bool rental,bool merchant)
    {
        var path=rental?OrderWitnessRoutes.Rental(shop,order):OrderWitnessRoutes.Repair(shop,order,merchant?"merchant":"customer");
        var customers=_witnessCustomers??Handler?.MauiContext?.Services.GetService<CustomerContext>();
        if(_shops is null||customers is null)return OpenOrderPortalAsync(path);
        return Navigation.PushAsync(new NativeOrderWitnessPage(_shops,customers,shop,order,rental?"rental-return":"repair-change",
            ct=>rental?_shops.RentalWitnessContextAsync(shop,order,ct):_shops.RepairWitnessContextAsync(shop,order,merchant,ct),
            (scope,reference)=>OpenOrderPortalAsync(reference is null?path:
                $"{path}?nativeVersion={scope.Version:D}&nativeContact={reference.ContactId:D}&nativeExcerpt={reference.ExcerptId:D}&nativeContract={reference.ContractId:D}")));
    }

    private async Task OpenOrderPortalAsync(string orderPath)
    {
        if (Uri.TryCreate(LocalBackendEndpoints.OrderPortal,UriKind.Absolute,out var site))
        {
            try { if(await _openOrderPortal(new Uri(site,orderPath)))return; }
            catch (Exception error) when (error is FeatureNotSupportedException or InvalidOperationException) { }
        }
        await DisplayAlertAsync("暂时无法打开订单见证","请在商汇网页用同一会员账号查看本单。","知道了");
    }

    private async void OnOpenMerchantAfterSale(object sender,EventArgs e)
    {
        if (_model.CurrentShop is not { CanManage: true } shop) return;
        var code=await DisplayPromptAsync("处理本店订单售后","输入本店订单的交易编号。");
        if (code is null || _model.CurrentShop?.Id!=shop.Id) return;
        if (Guid.TryParse(code,out var order))
            await Navigation.PushAsync(new OrderAfterSalePage(_shops,shop.Id,order,OrderAfterSaleRole.Merchant));
        else
            await DisplayAlertAsync("订单编号有误","请核对交易编号。","知道了");
    }

    private async void OnOpenAssignedFulfillment(object sender, EventArgs e)
    {
        if (_model.CurrentShop is not { } shop) return;
        var identifier = await DisplayPromptAsync("查找承办订单", "输入本店订单的交易编号。");
        if (identifier is null) return;
        if (!Guid.TryParse(identifier, out var key))
        {
            await DisplayAlertAsync("订单编号有误", "请核对订单的交易编号后重试。", "知道了");
            return;
        }
        if (_model.CurrentShop?.Id == shop.Id)
            await Navigation.PushAsync(new ServiceFulfillmentPage(_shops, shop.Id, key, worker: true));
    }

    private async void OnOpenBoardingPickup(object sender, EventArgs e)
    {
        if (_model.CurrentShop is not { } shop) return;
        await Navigation.PushAsync(new BoardingPickupPage(_shops, shop.Id));
    }
    private async void OnAddBundleClicked(object sender, EventArgs e)
    {
        if (BindingContext is StoreCheckoutViewModel vm && sender is Button { BindingContext: eShop.StoreCommerce.StoreBundleOption bundle })
            await vm.AddBundleCommand.ExecuteAsync(bundle);
    }

    private async void OnScanPickupEntry(object sender,EventArgs e)
    {
        if(BindingContext is StoreCheckoutViewModel vm)
            await OpenScannerAsync(async value=>{vm.PickupEntryInput=value;await vm.EnterPickupCommand.ExecuteAsync(null);});
    }

    private async void OnScanPickupProduct(object sender,EventArgs e)
    {
        if(BindingContext is StoreCheckoutViewModel vm)
            await OpenScannerAsync(async value=>{vm.PickupBarcodeInput=value;await vm.ScanPickupProductCommand.ExecuteAsync(null);});
    }

    private async Task OpenScannerAsync(Func<string,Task> result)
    {
        if(!OperatingSystem.IsAndroid()&&!OperatingSystem.IsIOS())return;
        var granted=await BarcodeScanning.Methods.AskForRequiredPermissionAsync();
        if(!granted&&!await DisplayAlertAsync("相机权限未开启","可以从相册选择二维码或条码，也可手动输入。","选图","手动输入"))
            return;
        if(_pickupScanner is null)
        {
            _pickupScanner=new BarcodeScannerView {IsVisible=false,ZIndex=100};
            _pickupScanner.BarcodeDetected+=async code=>{if(_scanResult is { } handler)await handler(code);};
            _pickupScanner.ImageBarcodeNotFound+=async()=>await DisplayAlertAsync("扫码","图片中未找到条码。","确定");
            _pickupScanner.CameraError+=async _=>await DisplayAlertAsync("扫码","相机暂不可用，可选图或手动输入。","确定");
            CheckoutSurface.Children.Add(_pickupScanner);
        }
        _scanResult=result;
        _pickupScanner.Open(granted);
    }

    private async void OnRotatePickupEntry(object sender,EventArgs e)
    {
        if(BindingContext is not StoreCheckoutViewModel {CurrentShop:{ } shop})return;
        if(!await DisplayAlertAsync("更换入口码","更换后旧入口码失效。","更换","返回"))return;
        try {await ShowCodeAsync("店铺入口码",(await _shops.RotatePickupEntryAsync(shop.Id,CancellationToken.None)).Code);}
        catch(Exception error){await DisplayAlertAsync("更换入口码",error.Message,"确定");}
    }

    private async void OnShowPickupCode(object sender,EventArgs e)
    {
        if(sender is Button {BindingContext:eShop.StoreCommerce.StoreOrder {PickupCode:{ } code}})
            await ShowCodeAsync("向店员出示提货码",code);
    }

    private async void OnShowPickupReceipt(object sender,EventArgs e)
    {
        if(BindingContext is StoreCheckoutViewModel {CurrentShop:{ } shop} &&
            sender is Button {BindingContext:eShop.StoreCommerce.StoreOrder {ElectronicReceiptToken:{ } token}})
            await Launcher.Default.OpenAsync(new Uri(_shops.PublicUrl($"api/hosted-shops/{shop.Id}/r#{token}")));
    }

    private async Task ShowCodeAsync(string title,string code)
    {
        using var data=QRCoder.QRCodeGenerator.GenerateQrCode(code,QRCoder.QRCodeGenerator.ECCLevel.M);
        using var qr=new QRCoder.PngByteQRCode(data);
        var bytes=qr.GetGraphic(8);
        var close=new Button {Text="关闭"};
        var page=new ContentPage {Content=new VerticalStackLayout {Padding=24,Spacing=12,Children=
            {new Label {Text=title,FontSize=16},new Image {Source=ImageSource.FromStream(()=>new MemoryStream(bytes)),HeightRequest=240},
             new Label {Text=code,LineBreakMode=LineBreakMode.CharacterWrap},close}}};
        close.Clicked+=async(_,_)=>await Navigation.PopModalAsync();
        await Navigation.PushModalAsync(page);
    }

    protected override void OnDisappearing(){_model.PropertyChanged-=OnCheckoutStateChanged;_pickupScanner?.Close();(BindingContext as StoreCheckoutViewModel)?.Stop();base.OnDisappearing();}
}
