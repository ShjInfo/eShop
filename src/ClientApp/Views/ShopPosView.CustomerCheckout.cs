using eShop.ClientApp.Services.Shops;
using eShop.Shop.API;

namespace eShop.ClientApp.Views;

public sealed partial class ShopPosView
{
    private PosCustomerCheckout _customerCheckout;
    private readonly Label _customerCheckoutStatus=new(){FontSize=12,AutomationId="PosCustomerCheckoutState"};
    private readonly VerticalStackLayout _customerCheckoutPanel=new(){Spacing=6};
    private View _checkoutProducts,_checkoutMembers,_checkoutCart,_customerCheckoutActions;
    private Button _checkoutClear,_sendCustomerCheckout,_completeCustomerCheckout,_viewCustomerReceipt;
    private bool HasCustomerCheckout=>_customerCheckout?.State is "PendingCustomer" or "CustomerConfirmed" or "CustomerReportedPaid";

    private View BuildCustomerCheckoutPanel()
    {
        _customerCheckoutPanel.Children.Clear();
        _sendCustomerCheckout=Action("发到手机","PosSendCustomerCheckout",SendCustomerCheckoutAsync);
        ToolTipProperties.SetText(_sendCustomerCheckout,"将本单预结算清单发送到已识别会员的街商汇");
        if(_checkoutMembers is Layout members)members.Add(_sendCustomerCheckout);
        _customerCheckoutPanel.Add(Action("本店入口码","PosShowShopPaymentEntry",_=>
        {
            var target=CurrentOperationsShop;
            return Navigation.PushModalAsync(new ShopPaymentEntryPage(target.Id,target.Name));
        }));
        _customerCheckoutPanel.Add(_customerCheckoutStatus);
        var refresh=Action("刷新客户确认","PosRefreshCustomerCheckout",ReadCustomerCheckoutAsync);
        var cancel=Action("撤回清单","PosCancelCustomerCheckout",CancelCustomerCheckoutAsync);
        var review=Action("核对付款申报","PosReviewCustomerReceipt",ReviewCustomerReceiptAsync);
        _completeCustomerCheckout=Action("完成收银","PosCompleteCustomerCheckout",CompleteCustomerCheckoutAsync);
        var actions=new FlexLayout{Wrap=Microsoft.Maui.Layouts.FlexWrap.Wrap,Children={refresh,review,_completeCustomerCheckout,cancel}};
        _customerCheckoutActions=actions;
        _customerCheckoutPanel.Add(actions);
        _viewCustomerReceipt=Action("查看本单小票","PosCustomerCompletedReceipt",async ct=>
        {
            if(_customerCheckout?.CompletedOrderId is not { } id)return;
            var receipt=await Get<eShop.Shop.API.PosReceipt>($"/pos/sales/{id}/receipt",ct);
            ShowReceipt(receipt);if(receipt.ElectronicToken is not null)OpenElectronicReceipt(receipt);
        });
        _customerCheckoutPanel.Add(_viewCustomerReceipt);return _customerCheckoutPanel;
    }

    private void RefreshCustomerCheckoutControls()
    {
        var held=HasCustomerCheckout;
        if(_customerCheckoutActions is not null)_customerCheckoutActions.IsVisible=held;
        if(_completeCustomerCheckout is not null)_completeCustomerCheckout.IsVisible=FeatureVersion>=43&&
            _customerCheckout is {State:"CustomerReportedPaid",ReceiptReview:"Received"};
        if(_viewCustomerReceipt is not null)_viewCustomerReceipt.IsVisible=_customerCheckout?.CompletedOrderId is not null;
        if(_checkoutProducts is not null)_checkoutProducts.IsEnabled=!held;
        if(_checkoutMembers is not null)_checkoutMembers.IsEnabled=!held;
        if(_checkoutCart is not null)_checkoutCart.IsEnabled=!held;
        if(_checkoutClear is not null)_checkoutClear.IsEnabled=!held;
        if(_sendCustomerCheckout is not null)
        {_sendCustomerCheckout.IsVisible=FeatureVersion>=40&&!held;_sendCustomerCheckout.IsEnabled=CanWrite&&!held&&_shift is not null&&_selectedMember is not null&&_cart.Count>0;}
        if(_posPay is not null)_posPay.IsVisible=!held;
        _customerCheckoutStatus.IsVisible=_customerCheckout is not null;
        _customerCheckoutStatus.Text=_customerCheckout is null?"":$"{PosMemberCheckoutPage.StateText(_customerCheckout.State)} · ¥{_customerCheckout.Amount:0.00}\n"
            +(_customerCheckout?.State=="Completed"?$"{(_customerCheckout.IsSimulated?"模拟付款已入账（未扣真钱）":"销售已入账")} · 小票 {_customerCheckout.ReceiptNumber}":held?"尚未完成收银入账。修改本单前请撤回。":"此清单已结束，未生成销售入账。实际资金另行核对。");
        if(_customerCheckout?.ReceiptReview is { } reviewed)_customerCheckoutStatus.Text+="\n到账核对："+(reviewed switch{"Received"=>"已核实到账（未入账）","NotFound"=>"暂未查到","AmountMismatch"=>"金额不符",_=>"待核对"});
    }

    private async Task SendCustomerCheckoutAsync(CancellationToken ct)
    {
        if(HasCustomerCheckout)throw new FormatException("请先撤回当前手机清单。");
        if(_selectedMember is null)throw new FormatException("请客户在街商汇登录后出示本店会员码。");
        var shift=RequireShift();var target=CurrentOperationsShop;var scope=_saleScope;
        if(_overrides.Count>0)throw new FormatException("改价商品暂不能发送手机，请先恢复原价后核对。");
        var points=string.IsNullOrWhiteSpace(_redeemPoints.Text)?0:Positive(_redeemPoints.Text,"抵扣积分");
        if(!string.IsNullOrWhiteSpace(_coupon.Text)&&_selectedCoupon is null)throw new FormatException("请先确认优惠券。");
        var lines=_cart.Values.OrderBy(x=>x.Product.Id).Select(x=>new PosSaleLine(x.Product.Id,x.Quantity)).ToArray();
        if(lines.Length==0)throw new FormatException("请先添加本单商品。");
        var request=new PosCustomerCheckoutInput(Guid.Empty,shift,_selectedMember.Code,lines,Subtotal-Discount,_selectedCoupon?.Code,points,scope);
        var key=OperationKey("customer-checkout",ShopRegistrationService.OperationFingerprint(request));request=request with{CheckoutKey=key};
        var result=await Post<PosCustomerCheckoutInput,PosCustomerCheckout>("/pos/customer-checkouts",request,key.ToString("N"),ct);
        if(scope!=_saleScope||target!=CurrentOperationsShop)return;
        ClosePosAssistance();_customerCheckout=result;RenderCart();
        _scanStatus.Text="已发送到本次平台客户的街商汇，等待客户核对；尚未收款。";
    }

    private async Task ReadCustomerCheckoutAsync(CancellationToken ct)
    {
        if(_customerCheckout is not { } current)return;
        var scope=_saleScope;var target=CurrentOperationsShop;
        var result=await Get<PosCustomerCheckout>($"/pos/customer-checkouts/{current.CheckoutKey:D}",ct);
        if(scope!=_saleScope||target!=CurrentOperationsShop||!ReferenceEquals(_customerCheckout,current))return;
        var held=HasCustomerCheckout;_customerCheckout=result;
        if(held&&result.State=="Completed")CompleteCheckout();
        if(held!=HasCustomerCheckout)RenderCart();else RefreshPosCheckout();
        if(!HasCustomerCheckout)_pending.Remove("customer-checkout");
    }

    private async Task PollCustomerCheckoutAsync(CancellationToken ct)
    {
        if(!HasCustomerCheckout||ct.IsCancellationRequested)return;
        try{await ReadCustomerCheckoutAsync(ct);}
        catch(OperationCanceledException)when(ct.IsCancellationRequested){}
        catch(Exception error){System.Diagnostics.Debug.WriteLine("POS customer confirmation refresh unavailable: "+error.GetType().Name);}
    }

    private async Task CancelCustomerCheckoutAsync(CancellationToken ct)
    {
        if(_customerCheckout is not { } current)return;
        var scope=_saleScope;var target=CurrentOperationsShop;
        if(current.State=="CustomerReportedPaid"&&!await DisplayAlertAsync("撤回已申报付款的清单","客户已申报付款，请先核对实际到账及后续处理。撤回清单不会退款，也不会生成销售入账。","已核对，撤回清单","继续核对"))return;
        ct.ThrowIfCancellationRequested();if(scope!=_saleScope||target!=CurrentOperationsShop)return;
        var result=await Post<PosCheckoutDecision,PosCustomerCheckout>($"/pos/customer-checkouts/{current.CheckoutKey:D}/cancel",new(false),null,ct);
        if(scope!=_saleScope||target!=CurrentOperationsShop)return;
        _customerCheckout=result;_pending.Remove("customer-checkout");RenderCart();
        _scanStatus.Text="手机清单已撤回，可以继续修改本单；此操作不收款也不退款。";
    }

    private async Task ReviewCustomerReceiptAsync(CancellationToken ct)
    {
        if(_customerCheckout is not {State:"CustomerReportedPaid"} current)throw new FormatException("客户尚未申报付款，请先刷新确认状态。");
        var target=CurrentOperationsShop;var scope=_saleScope;
        var choice=await DisplayActionSheetAsync("实际到账核对结果（不生成销售入账）","取消",null,"已核实到账","暂未查到到账","金额不符");
        var result=choice switch{"已核实到账"=>"Received","暂未查到到账"=>"NotFound","金额不符"=>"AmountMismatch",_=>null};if(result is null)return;
        var note=await DisplayPromptAsync("核对依据","填写实际核对的账户、到账参考信息或差异说明。不要填写密码。",maxLength:500);if(string.IsNullOrWhiteSpace(note))return;
        ct.ThrowIfCancellationRequested();if(scope!=_saleScope||target!=CurrentOperationsShop)return;
        var updated=await Post<PosCheckoutReceiptReview,PosCustomerCheckout>($"/pos/customer-checkouts/{current.CheckoutKey:D}/receipt-review",new(result,note.Trim()),null,ct);
        if(scope!=_saleScope||target!=CurrentOperationsShop)return;
        _customerCheckout=updated;RefreshPosCheckout();
    }

    private async Task CompleteCustomerCheckoutAsync(CancellationToken ct)
    {
        if(_customerCheckout is not {State:"CustomerReportedPaid",ReceiptReview:"Received"} current)
            throw new FormatException("请先核实到账并填写核对依据。");
        var target=CurrentOperationsShop;var scope=_saleScope;
        var sandbox=await Get<bool>("/pos/customer-checkouts/options",ct);
        var simulated=false;
        if(sandbox)
        {
            var choice=await DisplayActionSheetAsync("本单收款记录方式","取消",null,"实际商户收款","模拟付款（本机测试）");
            if(choice is not ("实际商户收款" or "模拟付款（本机测试）"))return;
            simulated=choice=="模拟付款（本机测试）";
        }
        PosCheckoutCompletion input;
        if(simulated)input=new(true);
        else
        {
            var confirmation=await ConfirmManualQrAsync(current.Amount,current.CheckoutKey,ct);
            if(confirmation is null)return;
            var (qr,reference,_)=confirmation.Value;
            input=new(false,qr.Id,qr.FundAccountId,reference);
        }
        if(!await DisplayAlertAsync(simulated?"确认模拟收银":"确认收银入账",
            $"{current.ShopName}\n本单 ¥{current.Amount:0.00}\n{current.Items.Sum(x=>x.Quantity):0.####} 件商品\n\n"+
            (simulated?"本机模拟付款，不扣真钱。":"请确认已核实实际到账。")+
            "将生成一次销售、库存及资金记录和小票；重复操作返回原结果。","确认入账","取消"))return;
        ct.ThrowIfCancellationRequested();if(scope!=_saleScope||target!=CurrentOperationsShop)return;
        var receipt=await Post<PosCheckoutCompletion,eShop.Shop.API.PosReceipt>($"/pos/customer-checkouts/{current.CheckoutKey:D}/complete",input,null,ct);
        if(scope!=_saleScope||target!=CurrentOperationsShop)return;
        _customerCheckout=await Get<PosCustomerCheckout>($"/pos/customer-checkouts/{current.CheckoutKey:D}",ct);
        if(scope!=_saleScope||target!=CurrentOperationsShop)return;
        _pending.Remove("customer-checkout");CompleteCheckout();ShowReceipt(receipt);
        await RefreshStockPanelsAsync(ct);
        Message((simulated?"模拟付款已入账（未扣真钱）":"销售已入账")+$" · 小票 {receipt.ReceiptNumber} · 客户消费历史已同步。");
    }

    private async Task RestoreCustomerCheckoutAsync(CancellationToken ct)
    {
        if(FeatureVersion<40||_shift is null)return;
        var scope=_saleScope;var target=CurrentOperationsShop;
        var active=await Get<PosCustomerCheckout[]>($"/pos/customer-checkouts/active?shiftId={_shift.Id}",ct);
        if(scope!=_saleScope||target!=CurrentOperationsShop)return;
        _customerCheckout=active.FirstOrDefault();RenderCart();
    }
}
