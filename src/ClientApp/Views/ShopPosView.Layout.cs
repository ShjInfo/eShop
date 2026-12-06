using eShop.Shop.API;

namespace eShop.ClientApp.Views;

public sealed partial class ShopPosView
{
    protected override bool CompactWorkspace=>true;
    protected override bool StreamlinedQuery=>true;
    protected override bool UsesFixedWorkspace=>true;
    private int _posSection;
    private readonly List<View> _posSections=[];
    private readonly List<Button> _posTabs=[];
    private Label _posCartCount,_posDue,_posPaymentState;
    private Button _posPay;
    private ScrollView _posMatchesScroll;
    private readonly List<PosProduct> _posFound=[];
    private readonly FlexLayout _posProductTiles=new() {Wrap=Microsoft.Maui.Layouts.FlexWrap.Wrap,Direction=Microsoft.Maui.Layouts.FlexDirection.Row,
        AlignContent=Microsoft.Maui.Layouts.FlexAlignContent.Start,AlignItems=Microsoft.Maui.Layouts.FlexAlignItems.Start};
    private readonly Picker _posCategory=new() {AutomationId="PosCategory",Title="当前结果分类",FontSize=14};
    private Grid _posWorkspaceBody;
    private bool _posCategoryLoading;
    private Grid _posAssistance;
    private async Task BuildPosWorkspaceAsync(CancellationToken ct)
    {
        foreach(var view in new View[]{_shiftStatus,_scanStatus,_memberStatus,_couponStatus,_lossResults,_summaryPanel,_matches,_cartPanel,_syncPanel,_syncStatus,_stockPanel,_dayPanel,_receiptPanel,_total,_customerCheckoutPanel})DetachPosView(view);
        _posSections.Clear();_posTabs.Clear();
        var workspace=new Grid {RowSpacing=8,RowDefinitions=[new(GridLength.Auto),new(GridLength.Star)]};
        var top=new VerticalStackLayout {Spacing=4};
        CreatePosViewModeButton();
        var shiftButton=Action("班次管理","PosGoToShift",_=>{SelectPosSection(1);return Task.CompletedTask;});
        var terminalRow=new Grid {ColumnSpacing=8,ColumnDefinitions=[new(GridLength.Star),new(GridLength.Auto),new(GridLength.Auto),new(GridLength.Auto),new(GridLength.Auto)]};
        _terminal.FontSize=BusinessPageTypography.BodySize;
        _terminal.Title=null;_terminal.MinimumWidthRequest=IsMobilePos?0:150;DetachPosView(_terminal);
        terminalRow.Add(_terminal);terminalRow.Add(_shiftStatus,1);terminalRow.Add(shiftButton,2);
        var refresh=Action("↻","PosRefresh",RefreshAsync);ToolTipProperties.SetText(refresh,"刷新本店终端、班次和商品");
        terminalRow.Add(refresh,3);terminalRow.Add(_posFullView,4);
        if(IsMobilePos)
        {
            terminalRow.Children.Remove(shiftButton);
            terminalRow.ColumnDefinitions.Clear();
            foreach(var length in new[]{GridLength.Star,GridLength.Auto,GridLength.Auto,GridLength.Auto})terminalRow.ColumnDefinitions.Add(new(length));
            Grid.SetColumn(refresh,2);Grid.SetColumn(_posFullView,3);
            refresh.MinimumWidthRequest=40;refresh.WidthRequest=40;refresh.Padding=0;
        }
        _shiftStatus.FontSize=BusinessPageTypography.CaptionSize;
        _shiftStatus.VerticalOptions=LayoutOptions.Center;
        top.Children.Add(terminalRow);
        var syncNotice=new Label {FontSize=12};
        syncNotice.SetDynamicResource(Label.TextColorProperty,"Muted2Color");
        syncNotice.SetBinding(Label.TextProperty,new Binding(nameof(Label.Text),source:_syncStatus));
        if(IsMobilePos){syncNotice.MaxLines=2;syncNotice.LineBreakMode=LineBreakMode.TailTruncation;}
        top.Children.Add(syncNotice);

        var tabs=new FlexLayout {Direction=Microsoft.Maui.Layouts.FlexDirection.Row,Wrap=Microsoft.Maui.Layouts.FlexWrap.Wrap};
        var titles=IsMobilePos?new[]{"收银","营业","小票","设备"}:new[]{"收银","班次与交接","小票与退货","设备与工具"};
        var mobileTabs=new Grid {ColumnSpacing=4,ColumnDefinitions=[new(GridLength.Star),new(GridLength.Star),new(GridLength.Star),new(GridLength.Star)]};
        for(var i=0;i<titles.Length;i++)
        {
            var section=i;var tab=new Button {Text=titles[i],AutomationId=$"PosWorkspaceTab{i}",FontSize=14,Padding=new Thickness(18,8),
                MinimumHeightRequest=44,CornerRadius=8,Margin=new Thickness(0,0,8,8)};
            tab.Clicked+=(_,_)=>SelectPosSection(section);_posTabs.Add(tab);tabs.Children.Add(tab);
            if(IsMobilePos){tabs.Children.Remove(tab);tab.Padding=new Thickness(4,6);tab.Margin=0;tab.FontSize=13;tab.MinimumWidthRequest=0;mobileTabs.Add(tab,i);}
        }
        top.Children.Add(IsMobilePos?mobileTabs:tabs);workspace.Add(top);
        var sale=BuildPosSaleWorkspace();var shift=new VerticalStackLayout {Spacing=12};
        var receipts=BuildPosReceiptWorkspace();var tools=new VerticalStackLayout {Spacing=12};
        _posSections.AddRange([sale,shift,receipts,tools]);
        _posWorkspaceBody=new Grid();
        foreach(var section in _posSections)
            _posWorkspaceBody.Children.Add(section==sale?section:new ScrollView {Content=section});
        workspace.Add(_posWorkspaceBody,0,1);

        if(SelectedTerminal is null)
            shift.Children.Add(BusinessPageTypography.Body("先选择终端再开班。尚无终端时，可由店主到“设备与工具”登记终端。"));
        var opening=new VerticalStackLayout {Spacing=10,Children={Field(IsMobilePos?"开始收银时的备用现金":FeatureVersion>=27?"开班期初现金":"备用金或实点现金",_cash),
            WriteAction(IsMobilePos?"开始收银":"开班","PosOpenShift",OpenAsync),Action(IsMobilePos?"查看本人收银记录":"查看班次 X/Z","PosShiftSummary",SummaryAsync)}};
        shift.Children.Add(PosSection(IsMobilePos?"本人收银记录":"当前班次",opening));
        if(CanClose&&FeatureVersion>=27)
        {
            var close=new VerticalStackLayout {Spacing=10};await AddDrawerControlsAsync(ct,close);
            shift.Children.Add(PosSection(IsMobilePos?"结束收银与营业核对":"关班、交接与日结",close,expanded:false));
        }
        else if(CanClose)
            shift.Children.Add(PosSection("关班与扫码对账",new VerticalStackLayout {Spacing=10,Children={Field("实点手工扫码",_qrCount),
                Field("扫码差异说明",_qrNote),Pair(WriteAction("关班","PosCloseShift",CloseAsync),WriteAction("关班后扫码对账","PosQrReconcile",ReconcileQrAsync))}}));
        shift.Children.Add(_summaryPanel);

        if(Role=="Owner"&&CanWrite)
            tools.Children.Add(PosSection("登记收银终端",new VerticalStackLayout {Spacing=10,Children={
                Pair(Field("终端名称",_terminalName),Field("仓库 ID",_warehouse)),Field("税率（小数）",_tax),
                Action("登记终端","PosRegisterTerminal",RegisterTerminalAsync)}},expanded:SelectedTerminal is null));
        tools.Children.Add(PosSection(IsMobilePos?"小票打印机":"扫码枪与小票打印机",BuildHardwareWorkspace(),expanded:false));
        var queue=new VerticalStackLayout {Spacing=8};AddQueuePanel(queue);
        tools.Children.Add(PosSection("现金单同步",queue,expanded:false));
        if(FeatureVersion>=29)
        {
            var stock=new VerticalStackLayout {Spacing=8};AddStockPanels(stock);
            tools.Children.Add(PosSection("库存预警",stock,expanded:false));
        }
        var loss=new VerticalStackLayout {Spacing=8};await LoadLossAsync(ct,loss);
        if(loss.Children.Count>0)tools.Children.Add(PosSection("防损与审批",loss,expanded:false));
        SetFixedWorkspace(workspace);SelectPosSection(_posSection);RefreshPosCheckout();
        await FindAsync("*",false,ct);
    }

    private View BuildPosSaleWorkspace()
    {
        _barcode.Placeholder="扫描条码，或输入商品名称／货号后回车";
        var search=new Grid {ColumnSpacing=8,ColumnDefinitions=[new(GridLength.Star),new(GridLength.Auto)]};
        search.Add(Field("找商品",_barcode));search.Add(Action("查找","PosFindProduct",ct=>FindAsync(_barcode.Text,false,ct)),1);
        search.ColumnDefinitions.Add(new(GridLength.Auto));
        search.Add(Action("扫码待命","PosScannerFocus",_=>{_memberScanOnly=false;RefreshMemberScanButton();_scanStatus.Text="";_barcode.Focus();return Task.CompletedTask;}),2);
        if(OperatingSystem.IsAndroid()||OperatingSystem.IsIOS())
        {search.ColumnDefinitions.Add(new(GridLength.Auto));search.Add(Action("扫一扫","PosCameraScan",OpenBarcodeCameraAsync),3);}
        if(IsMobilePos)
        {
            DetachPosView(_barcode);search.Children.Clear();_barcode.Placeholder="商品名／条码";search.ColumnDefinitions.Clear();
            search.ColumnDefinitions.Add(new(GridLength.Star));search.ColumnDefinitions.Add(new(GridLength.Auto));search.ColumnDefinitions.Add(new(GridLength.Auto));search.Add(_barcode);
            var find=Action("查找","PosFindProduct",ct=>FindAsync(_barcode.Text,false,ct));find.Padding=new Thickness(8,4);find.MinimumWidthRequest=48;search.Add(find,1);
            var camera=Action("相机扫码","PosCameraScan",OpenBarcodeCameraAsync);camera.Padding=new Thickness(10,6);camera.MinimumHeightRequest=44;camera.SetDynamicResource(BackgroundColorProperty,"PrimaryColor");camera.SetDynamicResource(Button.TextColorProperty,"OnPrimaryColor");search.Add(camera,2);
        }
        var products=new Grid {RowSpacing=8,RowDefinitions=[new(GridLength.Auto),new(GridLength.Auto),new(GridLength.Auto),new(GridLength.Star),new(GridLength.Auto)]};
        products.Add(search);
        var browsing=new Grid {ColumnSpacing=8,ColumnDefinitions=[new(GridLength.Auto),new(GridLength.Star)]};
        browsing.Add(Action("快捷商品","PosBrowseProducts",ct=>FindAsync("*",false,ct)));
        DetachPosView(_posCategory);browsing.Add(_posCategory,1);
        _posCategory.SelectedIndexChanged-=OnPosCategoryChanged;_posCategory.SelectedIndexChanged+=OnPosCategoryChanged;
        products.Add(browsing,0,1);
        _scanStatus.FontSize=12;products.Add(_scanStatus,0,2);
        DetachPosView(_posProductTiles);_posMatchesScroll=new ScrollView {Content=_posProductTiles,AutomationId="PosProductScroll"};
        products.Add(_posMatchesScroll,0,3);
        var stockNotice=new Label {FontSize=12};
        stockNotice.SetDynamicResource(Label.TextColorProperty,"WarningTokenColor");
        stockNotice.SetBinding(Label.TextProperty,new Binding(nameof(Label.Text),source:_posStockStatus));
        stockNotice.SetBinding(IsVisibleProperty,new Binding(nameof(Label.IsVisible),source:_posStockStatus));
        products.Add(stockNotice,0,4);
        var left=PosPanel(products);left.VerticalOptions=LayoutOptions.Fill;
        _checkoutProducts=products;

        _posCartCount=BusinessPageTypography.Section("本单 · 0 件","PosCartCount");
        var cartHeading=new Grid {ColumnDefinitions=[new(GridLength.Star),new(GridLength.Auto)],ColumnSpacing=8};
        cartHeading.Add(_posCartCount);_checkoutClear=Action("清空","PosClearCart",async ct=>
        {
            if(_cart.Count==0)return;
            if(!await DisplayAlertAsync("清空本单","清除本单商品与优惠券，不会生成收款或订单。","清空","返回"))return;
            ct.ThrowIfCancellationRequested();_cart.Clear();_overrides.Clear();_coupon.Text=_redeemPoints.Text="";RenderCart();
        });cartHeading.Add(_checkoutClear,1);
        var customer=new VerticalStackLayout {Spacing=8};
        customer.Children.Add(Pair(Field("会员码",_member),Action("查询会员","PosFindMember",ct=>MemberAsync(false,ct))));
        _member.Placeholder="扫描本店会员码后回车，或输入后查询";
        if(OperatingSystem.IsAndroid()||OperatingSystem.IsIOS())customer.Children.Add(Action("扫会员码","PosScanMember",ct=>OpenBarcodeCameraAsync(ct,member:true)));
        customer.Children.Add(new Label{Text="本店会员须先注册平台账号，由客户自愿加入；平台会员结账无需加入本店会员。",FontSize=12});
        if(FeatureVersion>=28)
        {_customerPhone.Keyboard=Keyboard.Telephone;customer.Children.Add(Field("已验证手机号（会员码优先）",_customerPhone));}
        customer.Children.Add(Field($"抵扣积分（{PosPointPolicy.PointsPerYuan} 分抵 1 元）",_redeemPoints));
        customer.Children.Add(Field("优惠券码",_coupon));customer.Children.Add(Action("应用优惠券","PosApplyCoupon",ApplyCouponAsync));
        if(CanOverride&&CanWrite)
        {customer.Children.Add(Field("单次券面额（有效期 7 天）",_discount));customer.Children.Add(Action("发行单次券","PosIssueCoupon",IssueCouponAsync));}
        var assistance=new VerticalStackLayout {Spacing=8,Children={_memberStatus,_couponStatus}};
        foreach(var status in new[]{_memberStatus,_couponStatus})
        {
            status.IsVisible=!string.IsNullOrWhiteSpace(status.Text);
            status.PropertyChanged-=OnPosStatusChanged;status.PropertyChanged+=OnPosStatusChanged;
        }
        if(FeatureVersion>=38&&!CurrentOperationsShop.Direct&&CanWrite&&_permissions.Contains("pos.cashier",StringComparer.Ordinal))
        {
            var pickup=new VerticalStackLayout {Spacing=8,Children={Field("提货码",_pickupCode),WriteAction("核对提货商品","PosRedeemPickup",RedeemPickupAsync)}};
            if(OperatingSystem.IsAndroid()||OperatingSystem.IsIOS())pickup.Children.Add(Action("扫提货码","PosScanPickup",ct=>OpenBarcodeCameraAsync(ct,member:false,pickup:true)));
            customer.Children.Add(PosSection("自提核销",pickup,expanded:false));
        }
        var memberButton=Action("会员／优惠","PosMemberOptions",_=>{ShowPosAssistance(customer);return Task.CompletedTask;});
        _memberScanButton=Action(IsMobilePos?"扫会员码":"扫码会员","PosMemberScan",ct=>IsMobilePos?OpenBarcodeCameraAsync(ct,member:true):BeginMemberScanForKeyboard());
        RefreshMemberScanButton();
        var memberActions=new FlexLayout {Wrap=Microsoft.Maui.Layouts.FlexWrap.Wrap,Children={_memberScanButton,memberButton,
            Action("移除会员","PosRemoveMember",_=>{RemoveMember();return Task.CompletedTask;})}};
        _checkoutMembers=memberActions;
        var footer=new VerticalStackLayout {Spacing=6};
        _total.FontSize=13;footer.Children.Add(_total);
        _posDue=BusinessPageTypography.Section("¥0.00","PosAmountDue");
        var amount=new Grid {ColumnDefinitions=[new(GridLength.Star),new(GridLength.Auto)]};
        amount.Add(BusinessPageTypography.Body("应收"));amount.Add(_posDue,1);footer.Children.Add(amount);
        _posPay=WriteAction("收款 ¥0.00","PosPay",PayAsync);_posPay.HorizontalOptions=LayoutOptions.Fill;
        _posPay.MinimumHeightRequest=52;_posPay.SetDynamicResource(BackgroundColorProperty,"PrimaryColor");_posPay.SetDynamicResource(Button.TextColorProperty,"OnPrimaryColor");
        footer.Children.Add(_posPay);
        footer.Children.Add(BuildCustomerCheckoutPanel());
        _posPaymentState=BusinessPageTypography.Body("请先选择终端并开班。","PosCheckoutState");_posPaymentState.FontSize=12;footer.Children.Add(_posPaymentState);
        if(IsMobilePos)return BuildMobileSaleWorkspace(search,products,cartHeading,memberActions,assistance);
        var checkout=new Grid {RowSpacing=6,RowDefinitions=[new(GridLength.Auto),new(GridLength.Auto),new(GridLength.Star),new(GridLength.Auto)]};
        checkout.Add(cartHeading);checkout.Add(memberActions,0,1);
        var cart=new Grid {RowDefinitions=[new(GridLength.Auto),new(GridLength.Star)]};cart.Add(assistance);
        _checkoutCart=new ScrollView {Content=_cartPanel,AutomationId="PosCartScroll"};
        cart.Add(_checkoutCart,0,1);checkout.Add(cart,0,2);checkout.Add(footer,0,3);
        var right=PosPanel(checkout);right.VerticalOptions=LayoutOptions.Fill;return new PosWorkspaceColumns(left,right);
    }

    private View BuildPosReceiptWorkspace()
    {
        var body=new VerticalStackLayout {Spacing=12,Children={BusinessPageTypography.Body("查询本店原单后查看小票，退货须核对原商品与数量。"),
            Pair(Field("原单 ID",_receiptId),Action("查询小票","PosReadReceipt",ReadReceiptAsync)),_receiptPanel}};
        if(CanRefund)
        {body.Children.Add(Pair(Field("退货商品行",_returnLine),Field("退货数量",_returnQuantity)));body.Children.Add(WriteAction("原单退货","PosRefund",RefundAsync));}
        return PosPanel(body);
    }

    private void SelectPosSection(int index)
    {
        _posSection=Math.Clamp(index,0,3);
        for(var i=0;i<_posSections.Count;i++)
        {
            _posSections[i].IsVisible=i==_posSection;
            if(_posWorkspaceBody is not null)((View)_posWorkspaceBody.Children[i]).IsVisible=i==_posSection;
            ApplyPosTabColors(_posTabs[i],i==_posSection);
        }
    }

    private static Border PosPanel(View body,string color=null)
    {
        var panel=new Border {Content=body,Padding=IsMobilePos?10:14,
            StrokeShape=new Microsoft.Maui.Controls.Shapes.RoundRectangle {CornerRadius=12},VerticalOptions=LayoutOptions.Start};
        panel.SetDynamicResource(Border.StrokeProperty,"LineColor");
        // color 参数为历史调用保留；样板页阶段统一走表面 Token，夜航字典在阶段 2 建立。
        panel.SetDynamicResource(BackgroundColorProperty,"SurfaceColor");return panel;
    }

    // 选项卡选中/未选中着色：切换时重设动态资源键，保证立即生效（WK-20261207-22 样板页）。
    private static void ApplyPosTabColors(Button tab,bool selected)
    {
        tab.SetDynamicResource(BackgroundColorProperty,selected?"PrimaryColor":"Surface2Color");
        tab.SetDynamicResource(Button.TextColorProperty,selected?"OnPrimaryColor":"Ink2Color");
    }

    private static View PosSection(string title,View body,bool expanded=true)
    {
        var layout=new VerticalStackLayout {Spacing=10};body.IsVisible=expanded;
        var toggle=new Button {Text=(expanded?"▾ ":"▸ ")+title,FontSize=14,FontAttributes=FontAttributes.Bold,MinimumHeightRequest=44,
            Padding=new Thickness(4,4),BackgroundColor=Colors.Transparent,HorizontalOptions=LayoutOptions.Fill};
        toggle.SetDynamicResource(Button.TextColorProperty,"Ink2Color");
        toggle.Clicked+=(_,_)=>{body.IsVisible=!body.IsVisible;toggle.Text=(body.IsVisible?"▾ ":"▸ ")+title;};
        layout.Children.Add(toggle);layout.Children.Add(body);return PosPanel(layout);
    }

    private static void DetachPosView(View view)
    {
        if(view.Parent is ScrollView scroll)scroll.Content=null;
        else if(view.Parent is Border border)border.Content=null;
        else if(view.Parent is Layout layout)layout.Children.Remove(view);
        else if(view.Parent is ContentView content)content.Content=null;
    }

    private void RenderPosProductMatch(PosProduct item)
    {
        _posFound.Add(item);
    }

    private void OnPosCategoryChanged(object sender,EventArgs args)
    {
        if(!_posCategoryLoading)RenderPosProductTiles();
    }

    private void RenderPosProductTiles()
    {
        _posProductTiles.Children.Clear();
        var category=_posCategory.SelectedIndex>0?_posCategory.SelectedItem?.ToString():null;
        foreach(var item in _posFound.Where(x=>category is null||string.Equals(x.Category?.Trim(),category,StringComparison.Ordinal)))
        {
            var tile=Action($"{item.Name}\n¥{PosDisplayMoney(item.Price)}",$"PosProduct{item.Id}",_=>{AddProduct(item);return Task.CompletedTask;});
            tile.FontSize=14;tile.WidthRequest=156;tile.HeightRequest=100;tile.Margin=new Thickness(0,0,8,8);
            tile.LineBreakMode=LineBreakMode.WordWrap;
            tile.Padding=10;tile.CornerRadius=10;tile.HorizontalOptions=LayoutOptions.Fill;
            tile.SetDynamicResource(Button.BackgroundColorProperty,"Surface2Color");
            tile.SetDynamicResource(Button.TextColorProperty,"InkColor");
            ToolTipProperties.SetText(tile,$"{item.Name} · {item.Sku??item.Barcode} · 点击添加一件");
            _posProductTiles.Children.Add(tile);
        }
        if(IsMobilePos)ResizeMobileProductTiles();
    }

    private void RefreshPosCategories()
    {
        _posCategoryLoading=true;
        _posCategory.ItemsSource=new[]{"全部分类（当前结果）"}.Concat(_posFound.Select(x=>x.Category?.Trim()).Where(x=>!string.IsNullOrWhiteSpace(x)).Distinct().OrderBy(x=>x)).ToArray();
        _posCategory.SelectedIndex=0;_posCategoryLoading=false;RenderPosProductTiles();
    }

    private void ShowPosAssistance(View body)
    {
        ClosePosAssistance();
        DetachPosView(body);
        var overlay=new Grid {ZIndex=40};
        overlay.SetDynamicResource(BackgroundColorProperty,"ScrimTokenColor");
        var close=Action("完成","PosCloseMemberOptions",_=>{ClosePosAssistance();RefreshPosCheckout();return Task.CompletedTask;});
        var panel=new Grid {Padding=16,RowSpacing=10,RowDefinitions=[new(GridLength.Auto),new(GridLength.Star),new(GridLength.Auto)],
            WidthRequest=Math.Min(420,Math.Max(240,PageSurface.Width-32)),HeightRequest=Math.Min(550,Math.Max(200,PageSurface.Height-32)),HorizontalOptions=LayoutOptions.Center,VerticalOptions=LayoutOptions.Center};
        panel.SetDynamicResource(BackgroundColorProperty,"SurfaceColor");
        panel.Add(BusinessPageTypography.Section("会员与优惠"));panel.Add(new ScrollView {Content=body},0,1);panel.Add(close,0,2);
        overlay.Add(panel);_posAssistance=overlay;PageSurface.Children.Add(overlay);
    }

    private void ClosePosAssistance()
    {if(_posAssistance is {} overlay){PageSurface.Children.Remove(overlay);_posAssistance=null;}}

    private void RenderPosCartRows()
    {
        _cartPanel.Children.Clear();
        if(HasCustomerCheckout)
        {
            foreach(var item in _customerCheckout.Items)
                _cartPanel.Add(new VerticalStackLayout{Spacing=4,Padding=new Thickness(0,8),Children={
                    BusinessPageTypography.Body($"{item.Name} × {item.Quantity:0.####}"),
                    BusinessPageTypography.Body($"单价 ¥{PosDisplayMoney(item.UnitPrice)} · 小计 ¥{PosDisplayMoney(item.Amount)}")}});
            RefreshPosCheckout();return;
        }
        if(_cart.Count==0)_cartPanel.Children.Add(new VerticalStackLayout {Spacing=8,Padding=new Thickness(10,34),Children={
            BusinessPageTypography.Section("本单还没有商品"),BusinessPageTypography.Body("扫描商品条码，或在上方输入名称、货号查找。")}});
        foreach(var item in _cart.Values)
        {
            var row=new Grid {ColumnDefinitions=[new(GridLength.Star),new(GridLength.Auto)],ColumnSpacing=10,Padding=new Thickness(0,10)};
            var name=BusinessPageTypography.Body(item.Product.Name);name.MaxLines=2;name.LineBreakMode=LineBreakMode.TailTruncation;
            var text=new VerticalStackLayout {Spacing=5,Children={name,BusinessPageTypography.Body($"单价 ¥{PosDisplayMoney(UnitPrice(item.Product))} · 小计 ¥{PosDisplayMoney(UnitPrice(item.Product)*item.Quantity)}")}};
            if(CanOverride)text.Children.Add(WriteAction("改价",$"PosPriceOverride{item.Product.Id}",ct=>OverridePriceAsync(item.Product,ct)));
            var minus=Action("−",$"PosRemove{item.Product.Id}",_=>
            {
                if(item.Quantity==1){_cart.Remove(item.Product.Id);_overrides.Remove(item.Product.Id);}
                else _cart[item.Product.Id]=(item.Product,item.Quantity-1);
                RenderCart();return Task.CompletedTask;
            });
            var plus=Action("＋",$"PosAdd{item.Product.Id}",_=>{AddProduct(item.Product);return Task.CompletedTask;});
            minus.MinimumWidthRequest=44;plus.MinimumWidthRequest=44;
            row.Add(text);row.Add(new HorizontalStackLayout {Spacing=5,VerticalOptions=LayoutOptions.Center,Children={minus,
                new Label {Text=item.Quantity.ToString(),FontSize=14,VerticalOptions=LayoutOptions.Center,MinimumWidthRequest=24,HorizontalTextAlignment=TextAlignment.Center},plus}},1);
            var divider=new BoxView {HeightRequest=1};
            divider.SetDynamicResource(BoxView.ColorProperty,"LineColor");
            _cartPanel.Children.Add(row);_cartPanel.Children.Add(divider);
        }
        RefreshPosCheckout();
    }

    private void RefreshPosCheckout()
    {
        var subtotal=HasCustomerCheckout?_customerCheckout.Subtotal:Subtotal;
        var discount=HasCustomerCheckout?_customerCheckout.Discount:Discount;
        var amount=HasCustomerCheckout?_customerCheckout.Amount:subtotal-discount;
        var units=HasCustomerCheckout?_customerCheckout.Items.Sum(x=>x.Quantity):_cart.Values.Sum(x=>x.Quantity);
        var lines=HasCustomerCheckout?_customerCheckout.Items.Length:_cart.Count;
        _total.Text=$"商品小计  ¥{PosDisplayMoney(subtotal)}\n优惠抵扣  ¥{PosDisplayMoney(discount)}";
        if(_posCartCount is not null)_posCartCount.Text=IsMobilePos?$"本单 · {units:0.####} 件 / {lines} 项":$"本单商品 · {units:0.####} 件 / {lines} 项";
        if(_posDue is not null)_posDue.Text=$"¥{PosDisplayMoney(amount)}";
        if(_posPay is not null){_posPay.IsEnabled=CanWrite&&_shift is not null&&_cart.Count>0&&!HasCustomerCheckout;_posPay.Text=$"收款 ¥{PosDisplayMoney(Subtotal-Discount)}";}
        UpdatePosFullView();
        if(_posPaymentState is not null)_posPaymentState.Text=HasCustomerCheckout?"此清单尚未完成收银入账，请勿重复登记收款。":!CanWrite?"当前为只读状态，不能收款。":_shift is null?"未开班，请在“班次与交接”选择终端并开班。":_cart.Count==0?"添加商品后即可核对结算。":"请核对本单商品、数量及优惠后结算。";
        RefreshCustomerCheckoutControls();
        if(IsMobilePos)RefreshMobileCheckout(units);

    }

    private static string PosDisplayMoney(decimal value)=>value.ToString("0.00##",System.Globalization.CultureInfo.InvariantCulture);

    private static void OnPosStatusChanged(object sender,System.ComponentModel.PropertyChangedEventArgs args)
    {
        if(args.PropertyName==Label.TextProperty.PropertyName&&sender is Label label)label.IsVisible=!string.IsNullOrWhiteSpace(label.Text);
    }

    private Task BeginMemberScanForKeyboard(){BeginMemberScan();return Task.CompletedTask;}
}

internal sealed class PosWorkspaceColumns : Grid
{
    private readonly View _items,_checkout;private bool? _wide;
    internal PosWorkspaceColumns(View items,View checkout)
    {_items=items;_checkout=checkout;ColumnSpacing=14;RowSpacing=14;Children.Add(items);Children.Add(checkout);}
    protected override void OnSizeAllocated(double width,double height)
    {
        base.OnSizeAllocated(width,height);if(width<=0)return;
        var wide=width>=680;if(_wide==wide)return;_wide=wide;
        ColumnDefinitions.Clear();RowDefinitions.Clear();ColumnDefinitions.Add(new(GridLength.Star));RowDefinitions.Add(new(GridLength.Star));
        if(wide){ColumnDefinitions[0].Width=new GridLength(3,GridUnitType.Star);ColumnDefinitions.Add(new(new GridLength(2,GridUnitType.Star)));SetColumn((BindableObject)_checkout,1);SetRow((BindableObject)_checkout,0);}
        else{RowDefinitions.Add(new(GridLength.Star));SetColumn((BindableObject)_checkout,0);SetRow((BindableObject)_checkout,1);}
    }
}
