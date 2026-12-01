using eShop.ClientApp.Services.Identity;
using eShop.ClientApp.Services.Pos;
using eShop.ClientApp.Services.Shops;
using eShop.Shop.API;

namespace eShop.ClientApp.Views;

public sealed class PosMemberCheckoutPage:ContentPage
{
    private readonly PosMemberCheckoutViewModel _model;
    private readonly Image _qr=new(){HeightRequest=220,WidthRequest=220,HorizontalOptions=LayoutOptions.Center,IsVisible=false,AutomationId="CustomerMemberQr"};
    private readonly VerticalStackLayout _checkouts=new(){Spacing=12};
    private BarcodeScannerView _scanner;
    private bool _scanning;
    private View _detailsOverlay;
    private int _detailGeneration;
    public PosMemberCheckoutPage(IPosMemberCheckoutService api,CustomerContext customers,IShopContext shops)
    {
        _model=new(api,customers,shops,new PosCheckoutPreferences(Preferences.Default));BindingContext=_model;Title="会员付款码";
        Shell.SetNavBarIsVisible(this,false);
        NavigationPage.SetHasNavigationBar(this,false);
        BackgroundColor=Color.FromArgb("#F4F7F6");
        var close=QuietButton("关闭","CustomerMemberClose");close.Clicked+=async(_,_)=>await Navigation.PopModalAsync();
        var more=QuietButton("⋯","CustomerPaymentMore");
        ToolTipProperties.SetText(more,"更多结账操作");SemanticProperties.SetDescription(more,"更多结账操作");
        more.Clicked+=async(_,_)=>
        {
            var action=await DisplayActionSheetAsync("结账操作","取消",null,"购物小票与付款","刷新清单");
            if(action=="购物小票与付款")
            {
                var choice=await DisplayActionSheetAsync("购物小票与付款（本机当前账号）","取消",null,
                    (_model.ReviewReceiptBeforePayment?"✓ ":"")+"先看购物小票",
                    (!_model.ReviewReceiptBeforePayment?"✓ ":"")+"直接进入付款");
                if(choice?.EndsWith("先看购物小票")==true)await _model.SetReviewReceiptBeforePaymentAsync(true);
                else if(choice?.EndsWith("直接进入付款")==true)await _model.SetReviewReceiptBeforePaymentAsync(false);
            }
            if(action=="刷新清单"){await _model.RefreshCommand.ExecuteAsync(null);await _model.ReadConsumptionPlanAsync();}
        };
        var heading=new Grid{ColumnDefinitions=[new(GridLength.Star),new(GridLength.Auto),new(GridLength.Auto)],ColumnSpacing=8};
        var title=BusinessPageTypography.Title("会员付款码","CustomerMemberTitle");
        title.VerticalOptions=LayoutOptions.Center;heading.Add(title);heading.Add(more,1);heading.Add(close,2);
        var shopName=new Label{FontSize=14,FontAttributes=FontAttributes.Bold,AutomationId="CustomerMemberShopName"};
        shopName.SetBinding(Label.TextProperty,"SelectedShop.Name");
        var history=QuietButton("消费历史","CustomerPaymentHistory");history.Clicked+=async(_,_)=>await OpenHistoryAsync();
        var terms=QuietButton("消费条款 ⓘ","CustomerPaymentTerms");terms.Clicked+=(_,_)=>OpenTerms();
        var shopActions=new FlexLayout{Wrap=Microsoft.Maui.Layouts.FlexWrap.Wrap,Children={history,terms}};
        var selected=new VerticalStackLayout{Spacing=5,IsVisible=false,Children={
            new Label{Text="本次结账店铺",FontSize=12,TextColor=Color.FromArgb("#6B7872")},shopName,shopActions}};
        void RefreshShopActions()
        {
            selected.IsVisible=_model.HasKnownShop;history.IsEnabled=_model.HasKnownShop;
            terms.IsEnabled=_model.CanViewConsumptionTerms;terms.TextColor=terms.IsEnabled?Color.FromArgb("#176C59"):Colors.Gray;
            terms.Opacity=terms.IsEnabled?1:0.5;ToolTipProperties.SetText(terms,_model.ConsumptionPlanStatus);
            SemanticProperties.SetDescription(terms,_model.ConsumptionPlanStatus);
            if(!_model.HasKnownShop)CloseDetails();
        }
        var renew=QuietButton("↻","CustomerPaymentRenew");
        ToolTipProperties.SetText(renew,"更新付款码");SemanticProperties.SetDescription(renew,"更新付款码");
        renew.SetBinding(Microsoft.Maui.Controls.Button.CommandProperty,nameof(_model.ShowCodeCommand));renew.SetBinding(IsEnabledProperty,nameof(_model.CanShowCode));
        var codeHeading=new Grid{ColumnDefinitions=[new(GridLength.Star),new(GridLength.Auto)]};
        var codeTitle=BusinessPageTypography.Section("向收银员出示");codeTitle.VerticalOptions=LayoutOptions.Center;
        codeHeading.Add(codeTitle);codeHeading.Add(renew,1);
        var scan=QuietButton("扫店铺码","CustomerMemberScanShop");scan.Clicked+=async(_,_)=>await ScanShopAsync();
        var summary=new Label{FontSize=12,HorizontalTextAlignment=TextAlignment.Center};summary.SetBinding(Label.TextProperty,nameof(_model.MemberSummary));
        var message=new Label{FontSize=12,TextColor=Color.FromArgb("#65726B"),AutomationId="CustomerMemberMessage"};message.SetBinding(Label.TextProperty,nameof(_model.Message));
        var busy=new ActivityIndicator{Color=Color.FromArgb("#176C59"),HeightRequest=28};
        busy.SetBinding(ActivityIndicator.IsRunningProperty,nameof(_model.IsWorking));
        busy.SetBinding(IsVisibleProperty,new Binding(nameof(_model.HasMember),converter:new CommunityToolkit.Maui.Converters.InvertedBoolConverter()));
        var preference=new Label{FontSize=12,HorizontalTextAlignment=TextAlignment.Center,TextColor=Color.FromArgb("#65726B"),AutomationId="CustomerCheckoutPreference"};
        preference.SetBinding(Label.TextProperty,nameof(_model.CheckoutPreferenceSummary));
        var codeCard=Card(new VerticalStackLayout{Spacing=12,Children={codeHeading,_qr,busy,summary,preference,scan}});
        var paymentCard=Card(new VerticalStackLayout{Spacing=14,Children={BusinessPageTypography.Section("待付款清单"),selected,_checkouts,message}});
        var body=new Grid{ColumnSpacing=18,RowSpacing=18,ColumnDefinitions=[new(GridLength.Star)],RowDefinitions=[new(GridLength.Auto),new(GridLength.Auto)]};
        body.Add(codeCard);body.Add(paymentCard,0,1);
        SizeChanged+=(_,_)=>
        {
            var wide=Width>=820;
            body.ColumnDefinitions=wide?[new(new GridLength(0.9,GridUnitType.Star)),new(new GridLength(1.1,GridUnitType.Star))]:[new(GridLength.Star)];
            Grid.SetColumn(paymentCard,wide?1:0);Grid.SetRow(paymentCard,wide?0:1);
        };
        var layout=new VerticalStackLayout{Spacing=18,Padding=20,MaximumWidthRequest=1000,HorizontalOptions=LayoutOptions.Fill,Children={heading,body}};
        Content=new Grid{Children={new ScrollView{Content=layout}}};
        _model.PropertyChanged+=(_,args)=>
        {
            if(args.PropertyName==nameof(_model.ReviewReceiptBeforePayment))RenderCheckouts();
            if(args.PropertyName is nameof(_model.HasKnownShop) or nameof(_model.CanViewConsumptionTerms) or nameof(_model.ConsumptionPlanStatus))RefreshShopActions();
            if(args.PropertyName==nameof(_model.MemberCode))
            {
                _qr.Source=null;_qr.IsVisible=_model.HasMember;
                if(_model.HasMember)
                {var bytes=QRCoder.PngByteQRCodeHelper.GetQRCode(_model.MemberCode,QRCoder.QRCodeGenerator.ECCLevel.M,6);_qr.Source=ImageSource.FromStream(()=>new MemoryStream(bytes));}
            }
        };
        _model.Checkouts.CollectionChanged+=(_,_)=>RenderCheckouts();
        RenderCheckouts();
        RefreshShopActions();
    }
    protected override async void OnAppearing(){base.OnAppearing();await _model.ActivateAsync();await _model.ShowCodeCommand.ExecuteAsync(null);}
    protected override void OnDisappearing(){_scanner?.Close();CloseDetails();_model.Stop();_qr.Source=null;base.OnDisappearing();}

    private void CloseDetails()
    {
        ++_detailGeneration;
        if(_detailsOverlay is not null&&PageContextHeader.Body(this) is Grid root)root.Remove(_detailsOverlay);
        _detailsOverlay=null;
    }
    private VerticalStackLayout OpenDetails(string title)
    {
        CloseDetails();var close=QuietButton("关闭","CustomerPaymentDetailClose");close.Clicked+=(_,_)=>CloseDetails();
        var heading=new Grid{ColumnDefinitions=[new(GridLength.Star),new(GridLength.Auto)]};
        heading.Add(BusinessPageTypography.Title(title));heading.Add(close,1);
        var content=new VerticalStackLayout{Spacing=12};
        var panel=new Grid{RowDefinitions=[new(GridLength.Auto),new(GridLength.Star)],RowSpacing=12,
            HorizontalOptions=LayoutOptions.Fill,VerticalOptions=LayoutOptions.Fill};
        panel.Add(heading);panel.Add(new ScrollView{Content=content},0,1);
        var card=Card(panel);card.Margin=new Thickness(0,24);card.WidthRequest=Math.Min(800,Math.Max(0,Width-48));card.HorizontalOptions=LayoutOptions.Center;
        void ResizeDetails(object sender,EventArgs args)=>card.WidthRequest=Math.Min(800,Math.Max(0,Width-48));
        SizeChanged+=ResizeDetails;
        card.Unloaded+=(_,_)=>SizeChanged-=ResizeDetails;
        _detailsOverlay=new Grid{BackgroundColor=Color.FromRgba(0,0,0,0.3),ZIndex=90,Children={card}};
        ((Grid)PageContextHeader.Body(this)).Add(_detailsOverlay);return content;
    }
    private void OpenTerms()
    {
        if(!_model.CanViewConsumptionTerms)return;
        var plan=_model.ConsumptionPlan;var content=OpenDetails(_model.SelectedShop.Name+" · 消费条款");
        content.Add(BusinessPageTypography.Section(plan.Name));
        content.Add(new Label{Text=plan.ConsumptionTerms,FontSize=14,LineBreakMode=LineBreakMode.WordWrap});
        content.Add(new Label{Text=$"条款版本 {plan.Version} · 仅供查看，不代表加入或同意本店会员计划。",FontSize=12,TextColor=Colors.Gray});
    }
    private async Task OpenHistoryAsync()
    {
        if(!_model.HasKnownShop)return;
        var shop=_model.SelectedShop;var content=OpenDetails(shop.Name+" · 我的消费历史");var generation=_detailGeneration;
        await Load(0);
        async Task Load(int page)
        {
            if(generation!=_detailGeneration||!_model.HasKnownShop)return;
            content.Children.Clear();content.Add(new Label{Text="正在读取本店消费记录…",FontSize=13});
            try
            {
                var data=await _model.ReadConsumptionHistoryAsync(page);
                if(generation!=_detailGeneration||data is null)return;
                content.Children.Clear();content.Add(new Label{Text=$"共 {data.Total} 笔 · 第 {data.PageIndex+1} 页 · 仅当前账号在本店的已付款消费记录（含退货状态）",FontSize=12,TextColor=Colors.Gray});
                if(data.Orders.Length==0)content.Add(new Label{Text="您在本店暂无消费记录。",FontSize=14});
                foreach(var order in data.Orders)
                {
                    var items=new VerticalStackLayout{Spacing=6,IsVisible=false};
                    foreach(var item in order.Items)items.Add(new Label{Text=$"{item.Name} × {item.Quantity:0.####} · {order.CurrencyCode} {item.Amount:0.00}",FontSize=13});
                    var state=order.Status switch{"Paid"=>"已支付","Refunded"=>"已退款","PartiallyRefunded"=>"部分退款","Cancelled"=>"已取消",_=>"已记录"};
                    var toggle=QuietButton($"{order.CreatedOnUtc.ToLocalTime():yyyy-MM-dd HH:mm} · {order.Number}\n原单 {order.CurrencyCode} {order.Amount:0.00} · {state} · {(order.IsSimulated?"模拟付款":order.Channel=="InStore"?"门店收银":"线上消费")} ▾","ConsumptionOrder"+order.Id);
                    toggle.Clicked+=(_,_)=>items.IsVisible=!items.IsVisible;
                    content.Add(new Border{Padding=10,Stroke=Color.FromArgb("#DFE7E2"),Content=new VerticalStackLayout{Spacing=6,Children={toggle,items}}});
                }
                var prev=QuietButton("上一页","ConsumptionPrevious");prev.IsEnabled=page>0;prev.Clicked+=async(_,_)=>await Load(page-1);
                var next=QuietButton("下一页","ConsumptionNext");next.IsEnabled=(page+1L)*data.PageSize<data.Total;next.Clicked+=async(_,_)=>await Load(page+1);
                prev.TextColor=prev.IsEnabled?Color.FromArgb("#176C59"):Colors.Gray;next.TextColor=next.IsEnabled?Color.FromArgb("#176C59"):Colors.Gray;
                if(data.Total>data.PageSize)content.Add(new HorizontalStackLayout{Spacing=12,Children={prev,next}});
            }
            catch(OperationCanceledException){}
            catch(Exception)
            {
                if(generation!=_detailGeneration)return;
                content.Children.Clear();content.Add(new Label{Text="本店消费记录暂不可用，请重试。",FontSize=13});
                var retry=QuietButton("重试","ConsumptionRetry");retry.Clicked+=async(_,_)=>await Load(page);content.Add(retry);
            }
        }
    }

    private async Task ScanShopAsync()
    {
        if(_scanning)return;_scanning=true;
        try
        {
            if(OperatingSystem.IsAndroid()||OperatingSystem.IsIOS())
            {
                var granted=await BarcodeScanning.Methods.AskForRequiredPermissionAsync();
                if(Window is null)return;
                if(_scanner is null)
                {
                    _scanner=new BarcodeScannerView{IsVisible=false,ZIndex=100};
                    _scanner.BarcodeDetected+=async value=>await _model.ScanShopAsync(value);
                    _scanner.CameraError+=async _=>await DisplayAlertAsync("扫码暂不可用","可从相册选择店铺入口码，或进入店铺后再打开会员付款码。","确定");
                    _scanner.ImageBarcodeNotFound+=async()=>await DisplayAlertAsync("未识别到二维码","请选择包含完整店铺入口码的图片。","确定");
                    ((Grid)PageContextHeader.Body(this)).Add(_scanner);
                }
                _scanner.Open(granted);
            }
            else
            {
                var value=await DisplayPromptAsync("扫描店铺入口码","使用扫码枪扫描，或粘贴店铺提供的平台入口码。","识别","取消",maxLength:64);
                if(value is not null)await _model.ScanShopAsync(value);
            }
        }
        catch(Exception){await DisplayAlertAsync("无法打开扫码","请重试，或通过搜索选择店铺。","确定");}
        finally{_scanning=false;}
    }

    private void RenderCheckouts()
    {
        _checkouts.Children.Clear();
        foreach(var checkout in _model.Checkouts)
        {
            var status=StateText(checkout.State);
            var body=new VerticalStackLayout{Spacing=8,Children={
                new Label{Text=checkout.ShopName,FontSize=14,FontAttributes=FontAttributes.Bold},
                new Label{Text=$"{status} · 清单 {checkout.CheckoutKey.ToString("N")[..8]}",FontSize=12,AutomationId="CustomerCheckoutState"},
                new Label{Text=$"{checkout.CreatedOnUtc.ToLocalTime():MM-dd HH:mm} · 有效至 {checkout.ExpiresOnUtc.ToLocalTime():HH:mm}",FontSize=12}}};
            var receipt=new VerticalStackLayout{Spacing=6,IsVisible=_model.ReviewReceiptBeforePayment};
            foreach(var item in checkout.Items)receipt.Add(new Label{Text=$"{item.Name} × {item.Quantity:0.####}\n单价 ¥{item.UnitPrice:0.00} · 小计 ¥{item.Amount:0.00}",FontSize=13});
            receipt.Add(new Label{Text=$"商品 ¥{checkout.Subtotal:0.00} · 优惠 ¥{checkout.Discount:0.00}",FontSize=12});
            if(!_model.ReviewReceiptBeforePayment)
            {
                var details=QuietButton("查看购物小票 ▾","CustomerCheckoutShowReceipt");
                details.Clicked+=(_,_)=>{receipt.IsVisible=!receipt.IsVisible;details.Text=receipt.IsVisible?"收起购物小票 ▴":"查看购物小票 ▾";};
                body.Add(details);
            }
            body.Add(receipt);
            body.Add(new Label{Text=$"应付 ¥{checkout.Amount:0.00}",FontSize=14,FontAttributes=FontAttributes.Bold,AutomationId="CustomerCheckoutAmount"});
            if(checkout.State is "PendingCustomer" or "CustomerConfirmed")
            {
                var actions=new FlexLayout{Wrap=Microsoft.Maui.Layouts.FlexWrap.Wrap};
                if(checkout.State=="PendingCustomer")
                {
                    var confirm=Button("确认清单，待付款","CustomerCheckoutConfirm");
                    confirm.Clicked+=async(_,_)=>
                    {if(await DisplayAlertAsync("核对本店清单",$"{checkout.ShopName}\n应付 ¥{checkout.Amount:0.00}\n\n仅确认商品与金额，不会扣款。","确认清单","返回核对"))await _model.DecideAsync(checkout,true);};
                    actions.Add(confirm);
                }
                var decline=Button("拒绝此清单","CustomerCheckoutDecline");decline.Clicked+=async(_,_)=>await _model.DecideAsync(checkout,false);actions.Add(decline);body.Add(actions);
                body.Add(new Label{Text=checkout.PaymentMethods.Length==0?"请按收银员指引付款。在线付款暂未开放。":
                    "本店支持："+string.Join("、",checkout.PaymentMethods.Select(MethodText))+"。请使用对应 App 扫描收银台收款码。",FontSize=12});
                if(checkout.State=="CustomerConfirmed")
                {
                    var reported=Button("我已付款，通知店员","CustomerCheckoutReportPaid");
                    reported.Clicked+=async(_,_)=>
                    {
                        var choice=await DisplayActionSheetAsync("实际使用的付款方式","取消",null,"微信","支付宝","其他方式");
                        var method=choice switch{"微信"=>"WeChat","支付宝"=>"Alipay","其他方式"=>"Other",_=>null};if(method is null)return;
                        if(!await DisplayAlertAsync("通知本店核实到账",$"{checkout.ShopName}\n金额 ¥{checkout.Amount:0.00}\n\n请确认已实际付款。此操作只是付款申报，店员核实前仍未完成收银。","已付款，通知店员","还未付款"))return;
                        var reference=await DisplayPromptAsync("付款参考信息","可填写支付订单号末尾或说明，便于店员核对（可留空）。",initialValue:"",maxLength:80);
                        if(reference is not null)await _model.ReportAsync(checkout,method,reference);
                    };
                    body.Add(reported);
                }
            }
            if(checkout.State=="CustomerReportedPaid")
            {
                body.Add(new Label{Text=$"已申报{MethodText(checkout.ReportedMethod)}付款，等待本店核实到账。",FontSize=12});
                body.Add(new Label{Text=checkout.ReceiptReview switch{
                    "Received"=>"本店已记录到账核对结果，仍须完成正式收银入账。",
                    "NotFound"=>"本店暂未查到到账，请联系收银员核对。",
                    "AmountMismatch"=>"到账金额与本单不符，请联系收银员核对。",_=>"店员尚未确认到账。"},FontSize=12});
            }
            if(checkout.State=="Completed")body.Add(new Label{Text=$"{(checkout.IsSimulated?"模拟付款已入账（未扣真钱）":"收银已完成")} · 小票 {checkout.ReceiptNumber}\n可在本店消费历史查看商品和金额。",FontSize=12});
            else body.Add(new Label{Text="此清单不是付款凭证，以本店最终收银结果为准。",FontSize=11});
            _checkouts.Add(new Border{Content=body,Padding=14,Stroke=Color.FromArgb("#D8E5DE"),StrokeThickness=1});
        }
        if(_model.Checkouts.Count==0)_checkouts.Add(new Label{Text="等待收银台发送清单…\n收到后自动显示，无需手动刷新。",FontSize=13,TextColor=Color.FromArgb("#65726B"),Margin=new Thickness(0,14)});
    }
    internal static string StateText(string state)=>state switch
    {"PendingCustomer"=>"待核对 · 未付款","CustomerConfirmed"=>"已确认 · 待付款","CustomerReportedPaid"=>"已申报付款 · 待店铺核实","Completed"=>"已完成收银", "CustomerDeclined"=>"已拒绝","Cancelled"=>"清单已撤回（不代表退款）","Expired"=>"已过期",_=>"状态待刷新"};
    private static string MethodText(string method)=>method switch{"WeChat"=>"微信","Alipay"=>"支付宝","Bank"=>"银行卡",_=>"其他方式"};
    private static Border Card(View content)=>new(){Content=content,Padding=20,BackgroundColor=Colors.White,Stroke=Color.FromArgb("#DFE7E2"),StrokeThickness=1,
        StrokeShape=new Microsoft.Maui.Controls.Shapes.RoundRectangle{CornerRadius=14}};
    private static Button QuietButton(string text,string id)=>new(){Text=text,AutomationId=id,FontSize=13,MinimumHeightRequest=44,MinimumWidthRequest=44,
        Padding=new Thickness(10,6),BackgroundColor=Colors.Transparent,TextColor=Color.FromArgb("#176C59")};
    private static Button Button(string title,string id,bool enabled=true)=>new(){Text=title,AutomationId=id,FontSize=13,MinimumHeightRequest=44,
        Padding=new Thickness(12,6),Margin=new Thickness(0,0,8,4),IsEnabled=enabled,BackgroundColor=Color.FromArgb("#176C59"),TextColor=Colors.White};
}
