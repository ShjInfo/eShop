using CommunityToolkit.Maui.Storage;
using eShop.ClientApp.Services.Shops;
using eShop.Shop.Backups;
using System.Text;
using CommunityToolkit.Maui.Views;
using Microsoft.Maui.Controls.Shapes;
using Microsoft.Maui.Layouts;

namespace eShop.ClientApp.Views;

// Does not inherit ShopFinancePage: backup/status must open even if the business database is damaged.
public sealed class ShopBackupView(ShopRegistrationService service):ContentPageBase,IQueryAttributable
{
    internal int? ShopId=>_id>0?_id:null;
    internal bool DirectShop=>_direct;
    private int _id;private bool _direct,_review,_wrapped,_busy,_visible;
    private CancellationTokenSource _life=new();
    private ShopBackupStatus _status;
    private readonly VerticalStackLayout _body=new() {Padding=16,Spacing=10};
    private VerticalStackLayout _panel;
    private string _section="overview";
    private bool _cloudExpanded;
    private Expander _cloudFold;
    private bool? _policyEnabled;
    private int? _policyInterval;
    private string _policyTarget;
    private readonly Label _message=new() {LineBreakMode=LineBreakMode.WordWrap};
    private string _reason="",_note="";
    private Guid _submission=Guid.NewGuid();
    private readonly Dictionary<string,string> _cloud=[];
    public void ApplyQueryAttributes(IDictionary<string,object> query)
    {
        var id=query.TryGetValue("shopId",out var value)&&int.TryParse(value?.ToString(),out var parsed)?parsed:0;
        if(_id!=id){_status=null;_reason="";_note="";_cloud.Clear();_submission=Guid.NewGuid();_section="overview";_cloudExpanded=false;_cloudFold=null;_policyEnabled=null;_policyInterval=null;_policyTarget=null;}
        _id=id;_direct=query.TryGetValue("direct",out var d)&&bool.TryParse(d?.ToString(),out var direct)&&direct;
        _review=query.TryGetValue("review",out var r)&&bool.TryParse(r?.ToString(),out var review)&&review;
        if(!_wrapped)
        {
            Title="备份与数据恢复";Content=new ScrollView {Content=_body,BackgroundColor=Color.FromArgb("#F4F7F5")};
            AdminNavigationHost.WrapChild(this,_review?"applications":"shop-backups");_wrapped=true;
            if(_review&&Content is AdminNavigationHost host)host.SetPageHeader(Title,"平台维护");
        }
    }
    protected override async void OnAppearing()
    {
        base.OnAppearing();_visible=true;
        if(_life.IsCancellationRequested){_life.Dispose();_life=new();}
        await RunAsync(LoadAsync);
        _=PollAsync(_life.Token);
    }
    protected override void OnDisappearing(){_visible=false;_life.Cancel();base.OnDisappearing();}
    private async Task PollAsync(CancellationToken ct)
    {
        try{while(_visible&&!ct.IsCancellationRequested){await Task.Delay(3000,ct);if(!_busy&&_status?.IsBusy==true)await RunAsync(LoadAsync);}}
        catch(OperationCanceledException){}
    }
    private async Task<T> Get<T>(string path="")=>await service.RecoveryAsync<T>(_id,_direct,HttpMethod.Get,path,_life.Token);
    private async Task<T> Post<T>(string path)=>await service.RecoveryAsync<T>(_id,_direct,HttpMethod.Post,path,_life.Token);
    private async Task<T> Post<T,TInput>(string path,TInput input)=>await service.RecoveryAsync<T,TInput>(_id,_direct,HttpMethod.Post,path,input,_life.Token);
    private async Task LoadAsync()
    {
        if(_id<=0)
        {
            var owned=(await service.GetStoreDirectoryAsync(true,_life.Token)).Where(s=>s.CanManage).ToArray();
            if(owned.Length!=1)throw new InvalidOperationException("请从本店经营菜单进入备份管理。");
            _id=owned[0].Id;
        }
        _status=await Get<ShopBackupStatus>();
        SyncPolicyDraft();
        Render();
    }
    private void SyncPolicyDraft()
    {_policyEnabled=_status.Policy.Enabled;_policyInterval=_status.Policy.IntervalMinutes;_policyTarget=_status.Policy.ExternalTargetId;}
    private async Task RunAsync(Func<Task> work)
    {
        if(_busy)return;_busy=true;
        try{await work();}
        catch(OperationCanceledException)when(_life.IsCancellationRequested){}
        catch(Exception error){_message.Text=error.Message;_message.IsVisible=true;if(!_body.Children.Contains(_message))_body.Children.Insert(0,_message);}
        finally{_busy=false;}
    }
    private Button Action(string title,string id,Func<Task> action,bool enabled=true,bool primary=false)
    {
        var button=new Button {Style=new Style(typeof(Button)),Text=title,AutomationId=id,HorizontalOptions=LayoutOptions.Start,IsEnabled=enabled,
            CornerRadius=8,Padding=new Thickness(16,9),FontSize=13,MinimumHeightRequest=40,
            BackgroundColor=primary?Color.FromArgb("#17664D"):Color.FromArgb("#EDF4F0"),TextColor=primary?Colors.White:Color.FromArgb("#245B46")};
        button.Clicked+=async(_,_)=>await RunAsync(action);return button;
    }
    private static Label Text(string value,bool heading=false)=>new() {Text=value,FontSize=heading?17:13,TextColor=Color.FromArgb(heading?"#233D32":"#66756D"),FontAttributes=heading?FontAttributes.Bold:FontAttributes.None,LineBreakMode=LineBreakMode.WordWrap};
    private static string Time(DateTimeOffset? value)=>value?.ToLocalTime().ToString("MM-dd HH:mm")??"尚无成功记录";
    private static Border Card(View content)=>new() {
        Content=content,Padding=16,BackgroundColor=Colors.White,Stroke=new SolidColorBrush(Color.FromArgb("#E0E8E3")),
        StrokeThickness=1,StrokeShape=new RoundRectangle {CornerRadius=12}
    };
    private static VerticalStackLayout Field(string caption,View input)
    {
        var label=Text(caption);label.FontAttributes=FontAttributes.Bold;label.TextColor=Color.FromArgb("#233D32");
        return new() {Spacing=8,Children={label,input}};
    }
    private static Border OverviewTile(string title,string summary,Button action)
    {
        action.VerticalOptions=LayoutOptions.Center;
        var row=new Grid {ColumnDefinitions=[new(GridLength.Star),new(GridLength.Auto)],ColumnSpacing=12};
        row.Add(new VerticalStackLayout {Spacing=6,Children={Text(title,true),Text(summary)}},0,0);row.Add(action,1,0);return Card(row);
    }
    private static FlexLayout Columns(params View[] views)
    {
        var row=new FlexLayout {Direction=FlexDirection.Row,Wrap=FlexWrap.Wrap,AlignItems=FlexAlignItems.Stretch};
        foreach(var view in views){view.Margin=4;FlexLayout.SetBasis(view,new FlexBasis(260));FlexLayout.SetGrow(view,1);row.Children.Add(view);}return row;
    }
    private static Expander Fold(string title,View content,bool expanded)
    {
        var caption=Text(title,true);var arrow=Text("展开 / 收起");
        var header=new Grid {ColumnDefinitions=[new(GridLength.Star),new(GridLength.Auto)],Padding=new Thickness(0,6),MinimumHeightRequest=40};
        header.Add(caption,0,0);header.Add(arrow,1,0);
        var fold=new Expander {Header=header,Content=content,IsExpanded=expanded};
        return fold;
    }
    private Button Navigate(string title,string key,bool selected=false,string suffix="")
    {
        var button=new Button {Style=new Style(typeof(Button)),Text=title,AutomationId="BackupSection_"+key+suffix,
            BackgroundColor=selected?Color.FromArgb("#17664D"):Colors.Transparent,TextColor=selected?Colors.White:Color.FromArgb("#51685B"),
            FontSize=14,FontAttributes=selected?FontAttributes.Bold:FontAttributes.None,CornerRadius=8,Padding=new Thickness(18,10),MinimumHeightRequest=44,Margin=3};
        button.Clicked+=(_,_)=>SelectSection(key);return button;
    }
    private void SelectSection(string key){_section=key;Render();}
    private Border Stat(string id,string caption,string value,string hint,string section,string link,bool attention=false)
    {
        var selected=_section==section;
        var number=Text(value,true);number.FontSize=19;number.TextColor=Color.FromArgb(attention?"#946018":"#17664D");
        var description=Text(hint);description.FontSize=11;description.MaxLines=1;description.LineBreakMode=LineBreakMode.TailTruncation;
        ToolTipProperties.SetText(description,hint);
        var entry=Text(link+" ›");entry.FontSize=12;entry.FontAttributes=FontAttributes.Bold;entry.TextColor=Color.FromArgb("#367653");
        var content=new VerticalStackLayout {Spacing=5,InputTransparent=true,Children={Text(caption),number,description,entry}};
        var surface=new Grid();
        var button=new Button {Style=new Style(typeof(Button)),Text="",BackgroundColor=Colors.Transparent,BorderWidth=0,
            CornerRadius=8,Padding=0,MinimumHeightRequest=88,AutomationId="BackupStatus_"+id};
        SemanticProperties.SetDescription(button,$"{caption}：{value}。{hint}。{link}");
        ToolTipProperties.SetText(button,link);
        button.Clicked+=(_,_)=>SelectSection(section);
#if ANDROID
        // Android native buttons do not reliably receive taps through this
        // transparent, pointer-enabled overlay. Use the visible card as the target.
        content.InputTransparent=false;content.MinimumHeightRequest=88;
        content.AutomationId="BackupStatus_"+id;
        SemanticProperties.SetDescription(content,$"{caption}：{value}。{hint}。{link}");
        var tap=new TapGestureRecognizer();tap.Tapped+=(_,_)=>SelectSection(section);
        content.GestureRecognizers.Add(tap);surface.Add(content);
#else
        surface.Add(button);surface.Add(content);
#endif
        var card=Card(surface);card.Padding=12;
        card.BackgroundColor=Color.FromArgb(selected?"#E7F3ED":"#FFFFFF");
        card.Stroke=new SolidColorBrush(Color.FromArgb(selected?"#438B68":"#E0E8E3"));
        card.StrokeThickness=selected?2:1;
        var pointer=new PointerGestureRecognizer();
        pointer.PointerEntered+=(_,_)=>card.Stroke=new SolidColorBrush(Color.FromArgb("#438B68"));
        pointer.PointerExited+=(_,_)=>card.Stroke=new SolidColorBrush(Color.FromArgb(selected?"#438B68":"#E0E8E3"));
        button.GestureRecognizers.Add(pointer);
        return card;
    }
    private void Render()
    {
        if(_cloudFold is not null){_cloudExpanded=_cloudFold.IsExpanded;_cloudFold=null;}
        _body.Children.Clear();
        _message.IsVisible=!string.IsNullOrWhiteSpace(_message.Text);
        _message.TextColor=Color.FromArgb("#946018");_body.Children.Add(_message);
        var s=_status;
        var selectedExternal=BackupStorageChoices.Connected(s.Destinations).FirstOrDefault(d=>d.Id==s.Policy.ExternalTargetId);
        var testExternal=BackupStorageChoices.IsTestDirectory(s.Policy.ExternalTargetId);
        _body.Children.Add(new VerticalStackLayout {Spacing=6,Children={Text("数据保护概况",true),Text("查看备份是否可用，再按需要管理存储或办理恢复与调整。所有操作仅针对当前店铺。")}});
        _body.Children.Add(Columns(
            Stat("latest","最近本机备份",Time(s.LastSuccessUtc),s.Policy.Enabled?$"自动备份已开启 · 每 {s.Policy.IntervalMinutes} 分钟":"自动备份未开启","records","查看备份记录",s.LastSuccessUtc is null),
            Stat("verified","隔离恢复验证",Time(s.LastVerifiedUtc),"在隔离库验证，不切换营业库","records","查看验证记录",s.LastVerifiedUtc is null),
            Stat("external","外部副本",testExternal?"尚无独立副本":!s.ExternalConfigured?"未配置":selectedExternal is not null?"存储可用":"目标暂不可用",testExternal?"请接入 U盘、NAS 或云存储":"每份备份的同步时间见备份记录","settings","管理备份存储",selectedExternal is null),
            Stat("key","恢复密钥",s.KeySavedAtUtc is null?"尚未另存":"已确认另存",s.KeySavedAtUtc is null?"请与主机和备份设备分开保管":Time(s.KeySavedAtUtc),"settings","查看密钥设置",s.KeySavedAtUtc is null)));
        if(!s.ToolsReady)_body.Children.Add(Card(Text("备份工具尚未配置，请联系平台；当前状态不能视为已有可恢复备份。")));
        if(!string.IsNullOrWhiteSpace(s.Error))_body.Children.Add(Card(Text(s.Error)));
        if(s.IsBusy)_body.Children.Add(Card(Text($"正在执行：{s.ActiveOperation}。可离开本页，后台继续执行；此处会自动刷新。")));
        var nav=new FlexLayout {Direction=FlexDirection.Row,Wrap=FlexWrap.Wrap};
        foreach(var (key,title) in new[]{("overview","备份概况"),("settings","备份设置"),("records","备份记录"),("cases","恢复与调整")})nav.Children.Add(Navigate(title,key,_section==key));
        _panel=new VerticalStackLayout {Spacing=12};
        var group=new VerticalStackLayout {Spacing=12,Children={nav,new BoxView {HeightRequest=1,BackgroundColor=Color.FromArgb("#E0E8E3")},_panel}};
        _body.Children.Add(Card(group));
        switch(_section)
        {
            case "settings":_panel.Children.Add(Text("备份设置",true));RenderPolicy();break;
            case "records":RenderRecords();break;
            case "cases":RenderCases(_panel);break;
            default:RenderOverview();break;
        }
    }
    private void RenderOverview()
    {
        var s=_status;
        _panel.Children.Add(Text("日常备份",true));
        _panel.Children.Add(Text("定期备份后，也要验证恢复结果。U盘或外部存储未连接时，本机备份仍继续执行。"));
        var actions=new FlexLayout {Direction=FlexDirection.Row,Wrap=FlexWrap.Wrap};
        foreach(var button in new[]{Action("立即备份","BackupRun",async()=>{_status=await Post<ShopBackupStatus>("/backup");Render();},s.ToolsReady&&!s.IsBusy,true),Action("刷新状态","BackupRefresh",LoadAsync),Navigate("查看备份记录","records",suffix:"Link")}){button.Margin=4;actions.Children.Add(button);}
        _panel.Children.Add(actions);
        var target=s.Policy.ExternalTargetId is null?"仅保存在本机":BackupStorageChoices.Connected(s.Destinations).FirstOrDefault(d=>d.Id==s.Policy.ExternalTargetId)?.Name??"需要重新选择备份存储";
        var active=s.Cases.Where(c=>c.State is not ("Completed" or "Rejected" or "Cancelled")).OrderByDescending(c=>c.CreatedAtUtc).FirstOrDefault();
        _panel.Children.Add(Columns(
            OverviewTile("自动备份与存储",(s.Policy.Enabled?$"已开启 · 每 {s.Policy.IntervalMinutes} 分钟":"自动备份未开启")+"\n"+target,Navigate("管理设置","settings",suffix:"Link")),
            OverviewTile("恢复与调整",active is null?"暂无进行中的申请\n数据库损坏办理恢复；账实差异办理调整。":StateText(active.State),Navigate(active is null?"查看申请":"申请进度","cases",suffix:"Link"))));
    }
    private void RenderPolicy()
    {
        var s=_status;
        var enabled=new Switch {IsToggled=_policyEnabled??s.Policy.Enabled,AutomationId="BackupEnabled"};
        enabled.Toggled+=(_,e)=>_policyEnabled=e.Value;
        _panel.Children.Add(Field("自动备份",new HorizontalStackLayout {Spacing=12,Children={enabled,Text("数据库所在主机运行时自动执行")}}));
        var intervals=new[]{15,30,60,180,1440};var interval=new Picker {ItemsSource=intervals.Select(n=>$"每 {n} 分钟").ToArray(),SelectedIndex=Array.IndexOf(intervals,_policyInterval??s.Policy.IntervalMinutes),AutomationId="BackupInterval"};
        interval.SelectedIndexChanged+=(_,_)=>_policyInterval=interval.SelectedIndex>=0?intervals[interval.SelectedIndex]:60;
        var destinations=BackupStorageChoices.Options(s.Destinations).ToList();
        var destination=new Picker {Title="请选择备份存储",ItemsSource=destinations,ItemDisplayBinding=new Binding(nameof(BackupDestination.Name)),SelectedIndex=destinations.FindIndex(d=>d.Id==(_policyTarget??"")),AutomationId="BackupDestination"};
        Button savePolicy=null;
        destination.SelectedIndexChanged+=(_,_)=>{_policyTarget=(destination.SelectedItem as BackupDestination)?.Id;if(savePolicy is not null)savePolicy.IsEnabled=destination.SelectedIndex>=0;};
        _panel.Children.Add(Columns(Field("备份间隔",interval),Field("外部副本存储",destination)));
        if(s.Policy.ExternalTargetId is not null&&!destinations.Any(d=>d.Id==s.Policy.ExternalTargetId))
            _panel.Children.Add(Text(BackupStorageChoices.IsTestDirectory(s.Policy.ExternalTargetId)
                ?"原存储为开发测试目录，已隐藏。请重新选择存储位置后保存；已有备份会保留。"
                :"原存储当前未连接。请接入原设备后刷新，或选择其他可用存储后保存。"));
        if(destinations.Count==1)_panel.Children.Add(Text("尚未接入外部存储。连接服务器上的 U盘、NAS 或接入云存储后，刷新此页即可选择。"));
        _panel.Children.Add(Text($"每小时副本保留 {s.Policy.HourlyRetentionDays} 天；每日副本保留 {s.Policy.DailyRetentionDays} 天。U盘请连接数据库所在主机；拔出后本机备份继续，重新插入后补传。外部副本不会自动删除，避免误删最后一份备份。"));
        savePolicy=Action("保存备份设置","BackupSavePolicy",async()=>
        {
            var selected=destination.SelectedItem as BackupDestination;
            if(selected is null)return;
            var policy=s.Policy with {Enabled=enabled.IsToggled,IntervalMinutes=interval.SelectedIndex>=0?intervals[interval.SelectedIndex]:60,ExternalTargetId=string.IsNullOrEmpty(selected?.Id)?null:selected.Id};
            _status=await service.RecoveryAsync<ShopBackupStatus,BackupPolicy>(_id,_direct,HttpMethod.Put,"/policy",policy,_life.Token);SyncPolicyDraft();Render();
        },destination.SelectedIndex>=0);
        _panel.Children.Add(savePolicy);
        if(!s.IsPlatformAdministrator)
            _panel.Children.Add(Action("另存恢复密钥","BackupSaveKey",async()=>
            {
                var export=await Get<RecoveryKeyExport>("/key");
                using var stream=new MemoryStream(Encoding.UTF8.GetBytes(export.Instructions+"\n\nShopId="+_id+"\nKey="+export.Key));
                var saved=await FileSaver.Default.SaveAsync($"街商汇-店铺{_id}-恢复密钥.txt",stream,_life.Token);
                if(saved.IsSuccessful){_status=await Post<ShopBackupStatus>("/key-saved");_message.Text="恢复密钥已另存，请与备份设备分开保管。";Render();}
            }));
        var permissions=new VerticalStackLayout {Spacing=10};
        permissions.Children.Add(Text("本机归档及外部副本均加密，校验后复制；云连接只使用HTTPS。备份服务持有运行所需密钥，受授权的平台运维技术上仍可能接触数据，这不是平台不可解密的零知识托管。店主可导出恢复密钥；请与主机、备份U盘分开保管，勿发给客服或聊天。云服务费用、地域和保留条款须由店主确认，本程序不会自动购买服务。"));
        _panel.Children.Add(Fold("存储安全与权限说明",permissions,false));

        var cloud=new VerticalStackLayout {Spacing=12};RenderCloud(cloud);
        var fold=Fold("云存储与第三方接入",cloud,_cloudExpanded);fold.AutomationId="BackupCloudDisclosure";
        _cloudFold=fold;_panel.Children.Add(fold);
    }
    private void RenderRecords()
    {
        _panel.Children.Add(Text("备份记录",true));
        _panel.Children.Add(Text($"最近 {_status.Backups.Take(10).Count()} 份备份 · 验证操作在隔离环境运行，不切换营业数据库。"));
        _panel.Children.Add(Action("刷新记录","BackupRefresh",LoadAsync));
        if(!_status.Backups.Any())_panel.Children.Add(Text("尚无备份记录，请先在备份概况创建一份备份。"));
        foreach(var backup in _status.Backups.Take(10))
        {
            var details=new VerticalStackLayout {Spacing=8,Children={
                Text($"{backup.CreatedAtUtc.ToLocalTime():yyyy-MM-dd HH:mm}  ·  {backup.Bytes/1024d/1024d:0.00} MB",true),
                Text($"恢复验证：{Time(backup.VerifiedAtUtc)}  ·  外部副本：{Time(backup.ExternalCopiedAtUtc)}")}};
            if(!string.IsNullOrWhiteSpace(backup.VerificationError))details.Children.Add(Text(backup.VerificationError));
            details.Children.Add(Action("隔离恢复验证","BackupVerify"+backup.Id,async()=>{_status=await Post<ShopBackupStatus>($"/backups/{backup.Id}/verify");Render();},!_status.IsBusy));
            _panel.Children.Add(Card(details));
        }
    }
    private void RenderCloud(VerticalStackLayout target)
    {
        target.Children.Add(Text("选择备份存储",true));
        target.Children.Add(Text("可选平台托管云备份、平台推荐的第三方服务，或店主已有的服务。选择推荐服务仅填写接入信息，不会开户、购买或上传营业数据；店主确认接入后才启用。已有服务无需更换服务商。"));
        if(_status.PlatformStorageService is {} platform)
        {
            target.Children.Add(Text(platform.Name,true));
            target.Children.Add(Text($"服务说明：{platform.ServiceUrl}\n存放区域：{platform.RegionDescription}\n费用及承担方：{platform.CostDescription}\n数据与访问：{platform.PrivacyDescription}\n启用指导：{platform.SetupInstructions}"));
        }
        if((_status.StorageServices?.Count??0)==0)
            target.Children.Add(Text("平台暂未发布第三方推荐清单。可接入已有S3兼容存储；平台托管项仅在平台实际配置服务后出现。"));
        foreach(var recommendation in _status.StorageServices??[])
        {
            var item=recommendation;
            target.Children.Add(Text(item.Name,true));
            target.Children.Add(Text($"服务说明：{item.ServiceUrl}\n存放区域：{item.RegionDescription}\n费用及承担方：{item.CostDescription}\n数据与访问：{item.PrivacyDescription}\n接入指导：{item.SetupInstructions}"));
            target.Children.Add(Action("选择此服务，填写接入信息","BackupService"+item.Id,()=>
            {
                _cloud["ServiceName"]=item.Name;_cloud["Endpoint"]=item.Endpoint??"";_cloud["Region"]=item.Region??"";
                // Do not carry credentials from another service into the selected service.
                _cloud.Remove("AccessKey");_cloud.Remove("SecretKey");Render();return Task.CompletedTask;
            },!_status.IsPlatformAdministrator&&!_status.IsBusy));
        }
        target.Children.Add(Text("接入店主已有第三方存储",true));
        target.Children.Add(Text("使用支持S3接口的服务，填写店主已有的专用桶和访问凭据；其他服务可由平台配置为批准的NAS／挂载目录。接入前测试写入、读取及删除本程序生成的探测对象，不上传店铺数据。不同厂商兼容性以测试结果为准。推荐服务及价格由平台确认，不在此承诺免费或自动开通。"));
        var fields=new Dictionary<string,Entry>();
        foreach(var (key,title,secret) in new[]{("ServiceName","服务商／自定义名称",false),("Endpoint","HTTPS服务端点",false),("Region","区域",false),("Bucket","专用存储桶",false),("Prefix","本店备份前缀",false),("AccessKey","Access Key",true),("SecretKey","Secret Key",true)})
        {
            var entry=new Entry {Text=_cloud.GetValueOrDefault(key)??"",Placeholder=title,IsPassword=secret,AutomationId="BackupCloud"+key};
            entry.TextChanged+=(_,e)=>_cloud[key]=e.NewTextValue??"";fields[key]=entry;target.Children.Add(Field(title,entry));
        }
        target.Children.Add(Action("测试接入并使用此存储","BackupCloudConnect",async()=>
        {
            var input=new CloudStorageInput(fields["ServiceName"].Text??"",fields["Endpoint"].Text??"",fields["Region"].Text??"",fields["Bucket"].Text??"",fields["Prefix"].Text??"",fields["AccessKey"].Text??"",fields["SecretKey"].Text??"");
            _status=await Post<ShopBackupStatus,CloudStorageInput>("/cloud",input);
            SyncPolicyDraft();
            _cloud.Remove("AccessKey");_cloud.Remove("SecretKey");_message.Text="已通过接入测试并选择此存储，之后只上传本店加密备份。";Render();
        },!_status.IsPlatformAdministrator&&!_status.IsBusy));
    }
    private void RenderCases(VerticalStackLayout target)
    {
        var s=_status;target.Children.Add(Text("数据恢复与期初调整申请",true));
        target.Children.Add(Text("平台审核与店主确认分开。批准申请不直接恢复或入账；恢复后先核对，再由平台复核开放营业。期初调整通过原有盘点、资金和凭证业务办理，申请不会重跑首次初始化。"));
        target.Children.Add(Action("刷新申请进度","RecoveryRefresh",LoadAsync));
        var active=s.Cases.Any(c=>c.State is not ("Completed" or "Rejected" or "Cancelled"));
        if(active)target.Children.Add(Text("本店已有未结束的申请，请在下方查看和处理，勿重复提交。"));
        if(!s.IsPlatformAdministrator&&!active)
        {
            var kind=new Picker {ItemsSource=new[]{"数据库损坏／误操作恢复","期初差异核对与调整"},SelectedIndex=0,AutomationId="RecoveryKind"};
            var backups=s.Backups.Where(b=>b.VerifiedAtUtc is not null&&b.VerificationError is null).ToArray();
            var backup=new Picker {Title="选择已验证的恢复备份",ItemsSource=backups.Select(b=>$"{b.CreatedAtUtc.ToLocalTime():yyyy-MM-dd HH:mm:ss} · {b.Bytes/1024d/1024d:0.00} MB · 已验证").ToArray(),SelectedIndex=backups.Length>0?0:-1,AutomationId="RecoveryBackup"};
            var reason=new Editor {Text=_reason,Placeholder="申请原因、涉及范围、需要恢复的时间点或调整依据",MaxLength=1000,AutoSize=EditorAutoSizeOption.TextChanges,MinimumHeightRequest=80,AutomationId="RecoveryReason"};
            reason.TextChanged+=(_,e)=>_reason=e.NewTextValue??"";
            target.Children.Add(Field("申请类型",kind));target.Children.Add(Field("恢复依据",backup));target.Children.Add(Field("申请说明",reason));
            target.Children.Add(Action("提交平台审核申请","RecoverySubmit",async()=>
            {
                await Post<RecoveryCase,RecoverySubmission>("/cases",new(_submission,kind.SelectedIndex==1?"Adjustment":"Restore",backup.SelectedIndex>=0?backups[backup.SelectedIndex].Id:null,_reason));
                _submission=Guid.NewGuid();_reason="";_message.Text="申请已提交，等待平台审核。营业数据库尚未切换，原账务保持不变。";await LoadAsync();
            },!s.IsBusy&&!active));
        }
        var note=new Editor {Text=_note,Placeholder="本次处理依据／核对结果及关联单据",MaxLength=1000,AutoSize=EditorAutoSizeOption.TextChanges,MinimumHeightRequest=70,AutomationId="RecoveryDecisionNote"};
        note.TextChanged+=(_,e)=>_note=e.NewTextValue??"";
        if(s.Cases.Any(c=>s.IsPlatformAdministrator ? c.State is "Submitted" or "OwnerConfirmed" or "ReadyForSwitch" or "ResultReview" : c.State is "Approved" or "RestoredPendingReconciliation" or "AdjustmentInProgress"))target.Children.Add(Field("本次处理依据与核对结果",note));
        foreach(var item in s.Cases.OrderByDescending(c=>c.CreatedAtUtc))
        {
            var caseBody=new VerticalStackLayout {Spacing=12};target.Children.Add(Card(caseBody));
            caseBody.Children.Add(Text($"{(item.Kind=="Restore"?"数据库恢复":"期初调整")} · {StateText(item.State)} · v{item.Revision}",true));
            caseBody.Children.Add(Text(item.Reason));
            caseBody.Children.Add(Text($"平台意见：{item.PlatformNote??"尚无"}\n核对结果：{item.ResultReference??"尚无"}"));
            async Task Decide(string action)
            {await Post<RecoveryCase,RecoveryDecision>($"/cases/{item.Id}/decision",new(item.Revision,action,_note));_note="";await LoadAsync();}
            if(s.IsPlatformAdministrator&&item.State=="Submitted")
            {
                caseBody.Children.Add(Action("同意按此方案继续核对","RecoveryApprove"+item.Id,()=>Decide("approve")));
                caseBody.Children.Add(Action("退回／驳回","RecoveryReject"+item.Id,()=>Decide("reject")));
            }
            if(!s.IsPlatformAdministrator&&item.State=="Approved")
                caseBody.Children.Add(Action("店主确认本次方案","RecoveryConfirm"+item.Id,async()=>
                {if(await DisplayAlertAsync("确认本次方案","请核对平台意见与恢复目标。这不会直接切换或清空营业数据。","确认方案","返回"))await Decide("confirm");}));
            if(!s.IsPlatformAdministrator&&item.State is "Submitted" or "Approved")caseBody.Children.Add(Action("撤销申请","RecoveryCancel"+item.Id,()=>Decide("cancel")));
            if(s.IsPlatformAdministrator&&item.State=="OwnerConfirmed")
                caseBody.Children.Add(Action("准备隔离候选恢复","RecoveryPrepare"+item.Id,async()=>{_status=await Post<ShopBackupStatus,RecoveryDecision>($"/cases/{item.Id}/prepare",new(item.Revision,"prepare",_note));Render();},!s.IsBusy));
            if(s.IsPlatformAdministrator&&item.State=="ReadyForSwitch")
            {
                if(!s.FormalSwitchEnabled)caseBody.Children.Add(Text("当前环境未启用正式恢复切换，可继续查看隔离验证结果。"));
                caseBody.Children.Add(Action("正式切换至已验证的恢复库","RecoveryExecute"+item.Id,async()=>
                {if(await DisplayAlertAsync("正式恢复切换","这将暂停营业写入，隔离保留原库与附件，并切换至已验证的恢复库。切换后仍须核对才能恢复营业。","执行已确认的恢复","返回"))
                    {_status=await Post<ShopBackupStatus,RecoveryDecision>($"/cases/{item.Id}/execute",new(item.Revision,"execute",_note));Render();}},!s.IsBusy&&s.FormalSwitchEnabled));
            }
            if(!s.IsPlatformAdministrator&&item.State is "RestoredPendingReconciliation" or "AdjustmentInProgress")
                caseBody.Children.Add(Action("提交核对结果供平台复核","RecoveryResult"+item.Id,()=>Decide("submit-result")));
            if(s.IsPlatformAdministrator&&item.State=="ResultReview")
                caseBody.Children.Add(Action("复核完成并确认恢复营业","RecoveryComplete"+item.Id,async()=>
                {if(await DisplayAlertAsync("复核确认","请确认核对依据与关联单据真实完整。恢复场景将开放本店营业写入；不会重复初始化。","确认复核完成","返回"))await Decide("complete");}));
        }
    }
    private static string StateText(string state)=>state switch
    {"Submitted"=>"待平台审核","Approved"=>"平台同意，待店主确认","OwnerConfirmed"=>"待准备隔离恢复","ReadyForSwitch"=>"候选恢复已验证，待正式切换","Switching"=>"正在恢复切换","RestoredPendingReconciliation"=>"恢复完成，待店主核对","AdjustmentInProgress"=>"已确认调整方案，按原业务办理","ResultReview"=>"待平台复核结果","Completed"=>"已完成","Rejected"=>"已驳回","Cancelled"=>"已撤销",_=>"状态待核查"};
}
