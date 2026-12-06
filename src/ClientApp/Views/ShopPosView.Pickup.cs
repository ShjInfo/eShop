using eShop.ClientApp.Services.Pos;
using eShop.Shop.API;

namespace eShop.ClientApp.Views;

public sealed partial class ShopPosView
{
    private readonly PosPickupScanSession _pickupPreviewSession=new();
    private Grid _pickupPreviewOverlay;
    private long _lastPickupHardwareFrame=-1000;
    private Services.Identity.CustomerContext.Scope _pickupPreviewCustomerScope;

    private void ClosePickupPreview()
    {
        _pickupPreviewSession.Clear();
        if(_pickupPreviewOverlay is not null)PageSurface.Children.Remove(_pickupPreviewOverlay);
        _pickupPreviewOverlay=null;
    }

    private async Task PreviewPickupAsync(string raw,CancellationToken ct)
    {
        if(SelectedTerminal is not { } terminal)throw new InvalidOperationException("请先选择本店终端，再扫描提货码。");
        if(!_pickupPreviewSession.TryOpen(raw))return;
        var version=_pickupPreviewSession.Version;var code=_pickupPreviewSession.Code;
        var target=CurrentOperationsShop;var scope=_saleScope;
        _pickupPreviewCustomerScope=_customerContext?.Current.Scope;
        bool Current()=>version==_pickupPreviewSession.Version&&scope==_saleScope&&target==CurrentOperationsShop&&
            SelectedTerminal?.Id==terminal.Id&&(_customerContext is null||_customerContext.IsCurrent(_pickupPreviewCustomerScope));
        try
        {
            var preview=await Post<PosPickupInput,PosPickupPreview>("/pos/pickup/preview",new(code,terminal.Id),null,ct);
            ct.ThrowIfCancellationRequested();if(!Current())return;
            ClosePosAssistance();
            var lines=new VerticalStackLayout{Spacing=8};
            foreach(var line in preview.Lines)lines.Add(new Label{Text=$"{line.ProductName} × {line.Quantity:0.####}",FontSize=14});
            var cancel=new Button{Text="取消",AutomationId="PosPickupCancel",FontSize=14};
            cancel.Clicked+=(_,_)=>{ClosePickupPreview();_barcode.Focus();};
            Button confirm=null;
            confirm=Action("确认交货","PosPickupConfirm",async token=>
            {
                // A repeated HID scanner Enter must never click the focused confirmation button.
                if(Environment.TickCount64-Interlocked.Read(ref _lastPickupHardwareFrame)<500)return;
                if(!Current()){ClosePickupPreview();return;}
                if(!_pickupPreviewSession.TryConfirm(version))return;
                confirmPickupEnabled(false);
                try
                {
                    var receipt=await Post<PosPickupInput,PosPickupResult>("/pos/pickup/redeem",new(code,terminal.Id),null,token);
                    token.ThrowIfCancellationRequested();if(!Current())return;
                    ClosePickupPreview();_pickupCode.Text="";
                    ShowElectronicReceipt(receipt.OrderNumber,_posService.ElectronicReceiptUrl(target,receipt.ElectronicToken));
                }
                finally{if(version==_pickupPreviewSession.Version)ClosePickupPreview();}
            });
            void confirmPickupEnabled(bool enabled){confirm.IsEnabled=enabled;cancel.IsEnabled=enabled;}
            var buttons=new HorizontalStackLayout{Spacing=12,Children={cancel,confirm}};
            var title=new Label{Text="核对提货商品",FontSize=16};
            var panel=new Grid{RowSpacing=12,RowDefinitions=[new(GridLength.Auto),new(GridLength.Auto),new(GridLength.Star),new(GridLength.Auto)]};
            panel.Add(title);panel.Add(new Label{Text=$"{preview.ShopName}\n订单 {preview.OrderNumber}\n已付款 {preview.CurrencyCode} {preview.Amount:0.00} · {preview.Lines.Sum(x=>x.Quantity):0.####} 件",FontSize=13},0,1);
            panel.Add(new ScrollView{Content=lines},0,2);panel.Add(buttons,0,3);
            var card=new Border{Padding=18,Margin=16,Content=panel};
            card.SetDynamicResource(BackgroundColorProperty,"SurfaceColor");
            card.SetDynamicResource(Border.StrokeProperty,"LineStrongColor");
            _pickupPreviewOverlay=new Grid{ZIndex=120,Children={card}};
            _pickupPreviewOverlay.SetDynamicResource(BackgroundColorProperty,"ScrimTokenColor");
            PageSurface.Children.Add(_pickupPreviewOverlay);
            _scanStatus.Text="请核对商品，点击确认交货；重复扫码不会自动交货。";
            _barcode.Focus();
        }
        catch{if(version==_pickupPreviewSession.Version)ClosePickupPreview();throw;}
        finally{if(version==_pickupPreviewSession.Version&&_pickupPreviewOverlay is null)_pickupPreviewSession.Clear();}
    }
}
