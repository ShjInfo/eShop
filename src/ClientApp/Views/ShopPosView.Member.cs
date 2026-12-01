using System.Net;
using eShop.ClientApp.Services.Pos;
using eShop.ClientApp.Services.Shops;
using eShop.Shop.API;

namespace eShop.ClientApp.Views;

public sealed partial class ShopPosView
{
    private bool _memberScanOnly;
    private Button _memberScanButton;

    private void BeginMemberScan()
    {
        StartDirectScanner();ResetDirectScanner();
        _memberScanOnly=!_memberScanOnly;
        if(_memberScanOnly){_member.Text="";_customerPhone.Text="";InvalidateMember();}
        _barcode.Text="";
        _scanStatus.Text=_memberScanOnly?"请扫描本店会员码；本次输入只识别会员，不加购商品。":"已回到商品扫码，可继续扫描商品或本店 M- 会员码。";
        RefreshMemberScanButton();_barcode.Focus();
    }

    private void RefreshMemberScanButton()
    {if(_memberScanButton is not null)_memberScanButton.Text=IsMobilePos?"扫会员码":_memberScanOnly?"取消扫会员":"扫码会员";}

    private void InvalidateMember()
    {
        _selectedMember=null;_memberStatus.Text="";_redeemPoints.Text="";
        _selectedCoupon=null;_couponStatus.Text="";_coupon.Text="";
        RenderCart();
    }

    private void RemoveMember()
    {
        _member.Text="";_customerPhone.Text="";InvalidateMember();
        _memberScanOnly=false;RefreshMemberScanButton();
        _memberStatus.Text="本单未关联会员。";
    }

    private async Task SubmitMemberBarcodeAsync()
    {
        if(SuppressScannerTextSubmit)return;
        if(_saleScope is null||string.IsNullOrWhiteSpace(_member.Text))return;
        _scans.Enqueue(new PosScanFrame(_member.Text,true));
        _member.Text="";
        await RunAsync(ScanAsync);
    }

    private async Task ReadMemberAsync(CancellationToken ct)
    {
        InvalidateMember();
        string code;
        try{code=PosMemberCode.Normalize(_member.Text);}
        catch(FormatException error){_memberStatus.Text=error.Message;return;}
        _member.Text=code;
        var target=CurrentOperationsShop;var scope=_saleScope;var terminal=SelectedTerminal;
        _memberStatus.Text="正在识别本店会员…";
        try
        {
            var found=PosMemberCode.IsPlatform(code)
                ?await Post<PosPlatformMemberLookup,PosMember>("/pos/platform-customer/identify",new(code),null,ct)
                :await Get<PosMember>("/pos/members/"+Uri.EscapeDataString(code),ct);
            ct.ThrowIfCancellationRequested();
            if(target!=CurrentOperationsShop||scope!=_saleScope||terminal!=SelectedTerminal||
                !string.Equals(_member.Text?.Trim(),code,StringComparison.OrdinalIgnoreCase))return;
            _selectedMember=found;_customerPhone.Text="";
            _memberStatus.Text=PosMemberCode.IsPlatform(found.Code)?$"平台会员 {PosMemberCode.Mask(found.Code)} · 不要求加入本店会员":$"本店会员 {PosMemberCode.Mask(found.Code)} · 可用积分 {found.Balance}";
            _memberScanOnly=false;RefreshMemberScanButton();
            _scanStatus.Text="会员已识别，可继续扫描商品。";
            RenderCart();
            if(_posAssistance is null)_barcode.Focus();
        }
        catch(ShopOperationsRequestException error) when(error.Status==HttpStatusCode.NotFound)
        {_memberStatus.Text=PosMemberCode.IsPlatform(code)?"平台会员码无效或已过期，请客户重新出示。":"本店未找到该会员，请核对已关联平台身份的本店会员码。";}
        catch(ShopOperationsRequestException error) when(error.Status==HttpStatusCode.BadRequest)
        {_memberStatus.Text="会员码格式无效，请出示本店会员码。";}
        catch(Exception error) when(IsTemporary(error,ct))
        {_memberStatus.Text="暂无法识别会员，旧会员及优惠已清除，请联网后重试。";}
    }
}
