using eShop.Chat;
using eShop.ClientApp.Services.Identity;
using eShop.ClientApp.Services.Shops;

namespace eShop.ClientApp.Views;

public class ContactDirectoryPage : ContentPage
{
    private readonly ShopRegistrationService _service;
    private readonly CustomerContext _customers;
    private readonly CustomerContext.Scope _scope;
    private readonly Func<ContactEntry,Task> _opened;
    private readonly int _shop;
    private readonly bool _returnToProduct;
    private readonly string _productName;
    private readonly VerticalStackLayout _entries=new(){Spacing=8},_add=new(){Spacing=10},_card=new(){Spacing=10},_body=new(){Spacing=10};
    private readonly Label _status=new(){FontSize=12},_expiry=new(){FontSize=12},_myExpiry=new(){FontSize=12};
    private readonly Entry _code=new(){Placeholder="粘贴邀请链接或名片码",MaxLength=2048},_recipient=new(){Placeholder="收件人用户名",MaxLength=256};
    private readonly Entry _inviteLink=new(){IsReadOnly=true,FontSize=12,Placeholder="邀请链接"};
    private readonly Image _qr=new(){WidthRequest=180,HeightRequest=180,IsVisible=false};
    private readonly Label _cardName=new(){FontSize=14},_candidateName=new(){FontSize=14,FontAttributes=FontAttributes.Bold};
    private readonly Border _candidate;
    private readonly BarcodeScannerView _scanner=new(){IsVisible=false,ZIndex=10};
    private readonly Button _request;
    private ContactCode _preview,_myCard;
    private ShopContactTarget _target;
    private CancellationTokenSource _lifetime;
    private PrivateContactView _privateChat;
    private bool _busy;
    private Guid? _lastRequest;
    private Button _addTab,_cardTab;

    public ContactDirectoryPage(ShopRegistrationService service,CustomerContext customers,CustomerContext.Scope scope,
        Func<ContactEntry,Task> opened=null,int shop=0,int product=0,string productName=null)
    {
        _service=service;_customers=customers;_scope=scope;_opened=opened;_shop=shop;_productName=productName;_returnToProduct=product>0;
        Title=shop>0?"联系店主":"添加联系人";
        var close=new Button{Text=shop>0&&product>0?"返回商品":"关闭",FontSize=13,MinimumHeightRequest=40,CornerRadius=7};StyleButton(close);
        close.Clicked+=async(_,_)=>await Navigation.PopModalAsync();
        var header=new Grid{ColumnDefinitions=[new(GridLength.Star),new(GridLength.Auto)]};
        header.Add(new Label{Text=Title,FontSize=16,VerticalOptions=LayoutOptions.Center});header.Add(close,1);
        if(shop==0){_addTab=Action("添加联系人",()=>TabAsync(false));_cardTab=Action("我的名片",()=>TabAsync(true));_body.Add(new HorizontalStackLayout{Spacing=8,Children={_addTab,_cardTab}});StyleButton(_addTab,true);}
        _add.Add(new Label{Text=shop>0?"联系对象已由店铺确定。添加后在会话中核对设备。":"识别后先核对名片，由对方决定是否同意添加。",FontSize=12});
        if(shop==0){
            var methods=new FlexLayout{Wrap=Microsoft.Maui.Layouts.FlexWrap.Wrap};
            if(OperatingSystem.IsAndroid()||OperatingSystem.IsIOS()||OperatingSystem.IsWindows()){
                methods.Add(Action("▣ 扫码",()=>ScanAsync(true)));
                var photo=new Button{Text="▧ 从图片识别",FontSize=13,MinimumHeightRequest=40,CornerRadius=7};
                StyleButton(photo);
                photo.Clicked+=async(_,_)=>{if(_busy)return;await RunAsync(()=>ScanAsync(false));if(_scanner.IsVisible)await _scanner.PickImageAsync();};
                methods.Add(photo);
            }
            _add.Add(methods);_add.Add(_code);_add.Add(Action("识别名片",PreviewAsync));
            _add.Add(Action(OperatingSystem.IsAndroid()?"发现通讯录好友":"手机号发现隐私设置",()=>Navigation.PushModalAsync(new PhoneContactDiscoveryPage(_service,_customers,_scope))));
        }
        _candidate=new Border{IsVisible=false,Padding=14,Stroke=Color.FromArgb("#D3E2D8"),BackgroundColor=Color.FromArgb("#F0F7F2"),Content=new VerticalStackLayout{Spacing=5,Children={_candidateName,new Label{Text="平台名片",FontSize=12},_expiry}}};
        _add.Add(_candidate);_request=Action("申请添加",RequestAsync);_request.IsVisible=false;_add.Add(_request);
        _card.Add(new Label{Text="向对方展示名片，或按账号发送邀请。",FontSize=12});
        _card.Add(Action("获取有效名片",ShowCardAsync));_card.Add(_cardName);_card.Add(_qr);_card.Add(_myExpiry);
        _card.Add(_inviteLink);
        _card.Add(new FlexLayout{Wrap=Microsoft.Maui.Layouts.FlexWrap.Wrap,Children={Action("复制邀请链接",CopyInviteAsync),Action("分享邀请",ShareInviteAsync),Action("预览名片",PreviewInviteAsync)}});
        _card.Add(new HorizontalStackLayout{Children={Action("复制名片码",CopyCardAsync),Action("保存二维码",SaveCardAsync)}});
        _card.Add(new Label{Text="按账号发送我的名片",FontSize=14});_card.Add(_recipient);_card.Add(Action("发送添加邀请",ShareAsync));_card.IsVisible=false;
        _body.Add(_add);_body.Add(_card);_body.Add(_status);
        _body.Add(new Label{Text="同意添加后，在私聊内核对双方屏幕上的配对码，完成后才可加密沟通。",FontSize=12});
        if(shop==0){_body.Add(_entries);_body.Add(new Label{Text="收到的申请与等待状态可在通讯录的「联系人申请」中查看。",FontSize=12});}
        var layout=new VerticalStackLayout{Padding=18,Spacing=10,MaximumWidthRequest=540,Children={header,_body}};
        var content=new Grid();content.Add(new ScrollView{Content=layout});content.Add(_scanner);Content=content;
        _code.Completed+=async(_,_)=>await RunAsync(PreviewAsync);
        _code.TextChanged+=(_,_)=>{_preview=null;_request.IsVisible=_candidate.IsVisible=false;};
        _scanner.BarcodeDetected+=async value=>{_scanner.Close();_code.Text=value;await RunAsync(PreviewAsync);};
        _scanner.CameraError+=_=>{_scanner.Close();_status.Text="无法打开相机，可改用名片码。";};
        _scanner.ImageBarcodeNotFound+=()=>{_scanner.Close();_status.Text="照片中找不到名片二维码。";};
    }
    private Task TabAsync(bool card){_scanner.Close();_card.IsVisible=card;_add.IsVisible=!card;StyleButton(_addTab,!card);StyleButton(_cardTab,card);return Task.CompletedTask;}
    protected override void OnAppearing(){base.OnAppearing();_lifetime=new();_customers.Changed+=AccountChanged;_=RunAsync(LoadAsync);_=WatchAsync(_lifetime.Token);}
    protected override void OnDisappearing(){_customers.Changed-=AccountChanged;_lifetime?.Cancel();_scanner.Close();_privateChat?.Close();base.OnDisappearing();}
    private void AccountChanged(){if(_customers.IsCurrent(_scope))return;MainThread.BeginInvokeOnMainThread(()=>{_lifetime?.Cancel();_scanner.Close();_privateChat?.Close();_entries.Clear();_body.Clear();_code.Text=_recipient.Text="";_preview=_myCard=null;_qr.Source=null;_inviteLink.Text="";_status.Text="账号已切换，请重新打开。";_body.Add(_status);});}
    private CancellationToken Check(){if(_lifetime is null||!_customers.IsCurrent(_scope)||!_scope.IsAuthenticated)throw new InvalidOperationException("请使用原账号重新打开通讯录。");_lifetime.Token.ThrowIfCancellationRequested();return _lifetime.Token;}
    private static void StyleButton(Button button,bool primary=false){button.BorderWidth=1;button.SetAppThemeColor(Button.BackgroundColorProperty,Color.FromArgb(primary?"#15563C":"#F4F8F5"),Color.FromArgb(primary?"#91D3AB":"#293A32"));button.SetAppThemeColor(Button.TextColorProperty,primary?Colors.White:Color.FromArgb("#204737"),Color.FromArgb(primary?"#133725":"#E3F3EA"));button.SetAppThemeColor(Button.BorderColorProperty,Color.FromArgb(primary?"#15563C":"#CCDCD3"),Color.FromArgb("#567264"));}
    private Button Action(string text,Func<Task> action){var b=new Button{Text=text,FontSize=13,MinimumHeightRequest=40,CornerRadius=7};StyleButton(b);b.Clicked+=async(_,_)=>{b.IsEnabled=false;try{await RunAsync(action);}finally{b.IsEnabled=true;Tick();}};return b;}
    private async Task RunAsync(Func<Task> action){if(_busy)return;_busy=true;try{Check();await action();}catch(OperationCanceledException){}catch(Exception e)when(e is IOException or HttpRequestException or InvalidOperationException){_status.Text=e.Message;}finally{_busy=false;}}
    private async Task WatchAsync(CancellationToken ct){using var timer=new PeriodicTimer(TimeSpan.FromSeconds(1));try{var count=0;while(await timer.WaitForNextTickAsync(ct)){await MainThread.InvokeOnMainThreadAsync(()=>{if(!ct.IsCancellationRequested)Tick();});if(++count%12==0)await MainThread.InvokeOnMainThreadAsync(()=>RunAsync(LoadAsync));}}catch(OperationCanceledException){}}
    private void Tick(){if(_preview is not null){var left=_preview.ExpiresOnUtc-DateTime.UtcNow;_expiry.Text=left>TimeSpan.Zero?$"名片有效期剩余 {Math.Ceiling(left.TotalMinutes)} 分钟":"名片已过期，请对方获取有效名片。";_request.IsEnabled=left>TimeSpan.Zero;}if(_myCard is not null)_myExpiry.Text=_myCard.ExpiresOnUtc>DateTime.UtcNow?$"有效至 {_myCard.ExpiresOnUtc.ToLocalTime():HH:mm}，获取时可能继续使用原有效码":"名片已过期，请获取有效名片。";}
    private async Task ScanAsync(bool camera){if(camera&&await Permissions.RequestAsync<Permissions.Camera>()!=PermissionStatus.Granted){_status.Text="未授予相机权限，可使用名片码。";return;}Check();_scanner.Open(camera);}
    private async Task PreviewAsync(){_request.IsVisible=false;var value=_code.Text?.Trim()??"";var card=await _service.PreviewContactCodeAsync(value,Check());Check();if(_code.Text?.Trim()!=value)return;_preview=card;_candidateName.Text=card.Name;_candidate.IsVisible=_request.IsVisible=true;Tick();}
    private string InviteUrl()=>_myCard.InviteUrl??_service.PublicUrl($"api/public/contact-invites/{ContactInvitations.Id(_myCard.Code):D}/page");
    private async Task EnsureCardAsync(){if(_myCard is null||_myCard.ExpiresOnUtc<=DateTime.UtcNow)await ShowCardAsync();Check();}
    private async Task ShowCardAsync(){var card=await _service.IssueContactCodeAsync(Check());Check();_myCard=card;_cardName.Text=card.Name;_inviteLink.Text=InviteUrl();_qr.Source=ImageSource.FromStream(()=>new MemoryStream(QRCoder.PngByteQRCodeHelper.GetQRCode(InviteUrl(),QRCoder.QRCodeGenerator.ECCLevel.M,6),false));_qr.IsVisible=true;Tick();}
    private async Task CopyInviteAsync(){await EnsureCardAsync();await Clipboard.Default.SetTextAsync(InviteUrl());_status.Text="邀请链接已复制，打开后先核对名片。";}
    private async Task ShareInviteAsync(){await EnsureCardAsync();await Share.Default.RequestAsync(new ShareTextRequest{Title="街商汇联系人邀请",Text=_myCard.Name+" 邀请你添加联系人；对方同意后仍须核对设备。",Uri=InviteUrl()});}
    private async Task PreviewInviteAsync(){await EnsureCardAsync();await Browser.Default.OpenAsync(_service.PublicUrl($"api/public/contact-invites/{ContactInvitations.Id(_myCard.Code):D}/page"),BrowserLaunchMode.External);}
    private async Task CopyCardAsync(){if(_myCard is null||_myCard.ExpiresOnUtc<=DateTime.UtcNow)await ShowCardAsync();Check();await Clipboard.Default.SetTextAsync(_myCard.Code);_status.Text="名片码已复制。";}
    private async Task SaveCardAsync(){await EnsureCardAsync();var bytes=QRCoder.PngByteQRCodeHelper.GetQRCode(InviteUrl(),QRCoder.QRCodeGenerator.ECCLevel.M,6);using var stream=new MemoryStream(bytes);var result=await CommunityToolkit.Maui.Storage.FileSaver.Default.SaveAsync("街商汇-我的名片.png",stream,Check());Check();_status.Text=result.IsSuccessful?"二维码已保存。":"未保存二维码。";}
    private static string Result(ContactEntry row)=>row.State=="Accepted"?"已添加，可打开私聊核对本机设备。":row.State=="Declined"?"该申请已拒绝，暂不能重复申请。":"申请已发送，等待对方同意。可以关闭继续工作。";
    private async Task RequestAsync(){ContactEntry row;if(_shop>0){if(_target is null)return;if(_target.Contact is {Incoming:true,State:"Pending"} incoming)row=await _service.DecideContactAsync(incoming.Id,true,Check());else row=await _service.RequestShopContactAsync(_shop,_target.OwnerPerson,Check());}else{if(_preview is null)return;if(_preview.ExpiresOnUtc<=DateTime.UtcNow)throw new InvalidOperationException("名片已过期，请重新识别。");row=await _service.AddContactAsync(_preview.Code,Check());_code.Text="";}Check();_lastRequest=row.Id;_status.Text=Result(row);await LoadAsync();}
    private async Task ShareAsync(){var name=_recipient.Text?.Trim();if(string.IsNullOrEmpty(name))throw new InvalidOperationException("请输入收件人用户名。");var row=await _service.ShareContactAsync(name,Check());Check();_recipient.Text="";_status.Text=Result(row);await LoadAsync();}
    private async Task OpenAsync(ContactEntry contact){Check();if(_opened is not null){await Navigation.PopModalAsync();await _opened(contact);}else await Navigation.PushModalAsync(new PrivateContactPage(_service,_customers,_scope,contact));}
    private async Task LoadAsync(){
        if(_privateChat is not null)return;
        if(_shop>0){var target=await _service.ShopContactTargetAsync(_shop,Check());Check();_target=target;
            if(target.Contact is {State:"Accepted"} contact){_privateChat=new PrivateContactView(_service,_customers,_scope,contact,new Button{Text=_returnToProduct?"返回商品":"关闭"},()=>Navigation.PopModalAsync(),consultationName:_productName);Content=_privateChat;return;}
            _candidate.IsVisible=true;_candidateName.Text=target.Name;_expiry.Text=target.Contact is {State:"Pending"}?"等待对方同意，可关闭后再回来查看。":"核对店主后申请添加。";_request.IsVisible=!target.IsSelf;_request.IsEnabled=target.Contact is not {State:"Pending",Incoming:false};_request.Text=target.Contact is {State:"Pending",Incoming:true}?"同意添加后核对设备":"申请添加";if(target.IsSelf)_status.Text="这是你经营的店铺，请从通讯录回复客户。";return;}
        var rows=await _service.ContactsAsync(Check());Check();_entries.Clear();
        foreach(var row in rows.Where(r=>r.Id==_lastRequest)){
            var box=new VerticalStackLayout{Spacing=4};box.Add(new Label{Text=$"{row.Name} · {(row.State=="Accepted"?"已添加":row.State=="Declined"?"已拒绝":row.Incoming?"收到添加申请":"等待对方同意")}",FontSize=14});
            if(row.UpdatedOnUtc is {} date)box.Add(new Label{Text=DateTime.SpecifyKind(date,DateTimeKind.Utc).ToLocalTime().ToString("MM-dd HH:mm"),FontSize=11});
            if(row.State=="Accepted")box.Add(Action("打开私聊 · 核对本机设备",()=>OpenAsync(row)));
            if(row.State=="Pending"&&row.Incoming)box.Add(new HorizontalStackLayout{Spacing=6,Children={Action("同意添加",async()=>{await _service.DecideContactAsync(row.Id,true,Check());await LoadAsync();}),Action("拒绝",async()=>{await _service.DecideContactAsync(row.Id,false,Check());await LoadAsync();})}});
            _entries.Add(box);
        }

    }
}
