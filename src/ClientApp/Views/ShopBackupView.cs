using CommunityToolkit.Maui.Storage;
using eShop.ClientApp.Services.Shops;
using eShop.Shop.Backups;
using System.Text;

namespace eShop.ClientApp.Views;

// Does not inherit ShopFinancePage: backup/status must open even if the business database is damaged.
public sealed class ShopBackupView(ShopRegistrationService service):ContentPageBase,IQueryAttributable
{
    internal int? ShopId=>_id>0?_id:null;
    internal bool DirectShop=>_direct;
    private int _id;private bool _direct,_review,_wrapped,_busy,_visible;
    private CancellationTokenSource _life=new();
    private ShopBackupStatus _status;
    private readonly VerticalStackLayout _body=new() {Padding=16,Spacing=12};
    private readonly Label _message=new() {LineBreakMode=LineBreakMode.WordWrap};
    private string _reason="",_note="";
    private Guid _submission=Guid.NewGuid();
    private readonly Dictionary<string,string> _cloud=[];
    public void ApplyQueryAttributes(IDictionary<string,object> query)
    {
        var id=query.TryGetValue("shopId",out var value)&&int.TryParse(value?.ToString(),out var parsed)?parsed:0;
        if(_id!=id){_status=null;_reason="";_note="";_cloud.Clear();_submission=Guid.NewGuid();}
        _id=id;_direct=query.TryGetValue("direct",out var d)&&bool.TryParse(d?.ToString(),out var direct)&&direct;
        _review=query.TryGetValue("review",out var r)&&bool.TryParse(r?.ToString(),out var review)&&review;
        if(!_wrapped)
        {
            Title="备份与数据恢复";Content=new ScrollView {Content=_body};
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
        _status=await Get<ShopBackupStatus>();Render();
    }
    private async Task RunAsync(Func<Task> work)
    {
        if(_busy)return;_busy=true;
        try{await work();}
        catch(OperationCanceledException)when(_life.IsCancellationRequested){}
        catch(Exception error){_message.Text=error.Message;if(!_body.Children.Contains(_message))_body.Children.Insert(0,_message);}
        finally{_busy=false;}
    }
    private Button Action(string title,string id,Func<Task> action,bool enabled=true)
    {
        var button=new Button {Text=title,AutomationId=id,HorizontalOptions=LayoutOptions.Start,IsEnabled=enabled,CornerRadius=8,Padding=new Thickness(16,9)};
        button.Clicked+=async(_,_)=>await RunAsync(action);return button;
    }
    private static Label Text(string value,bool heading=false)=>new() {Text=value,FontSize=heading?18:14,FontAttributes=heading?FontAttributes.Bold:FontAttributes.None,LineBreakMode=LineBreakMode.WordWrap};
    private static string Time(DateTimeOffset? value)=>value?.ToLocalTime().ToString("MM-dd HH:mm")??"尚无成功记录";
    private void Render()
    {
        _body.Children.Clear();_body.Children.Add(_message);
        var s=_status;
        _body.Children.Add(Text($"{s.ShopName} · 备份与数据恢复",true));
        _body.Children.Add(Text("数据库损坏先恢复备份；数据完整但账实不符时办理盘点或调整。这里不会直接重置或清空数据库。"));
        _body.Children.Add(Text($"本机备份：{Time(s.LastSuccessUtc)}\n隔离恢复验证：{Time(s.LastVerifiedUtc)}\n外部副本：{(!s.ExternalConfigured?"未配置":s.ExternalAvailable?"已配置（同步时间见下方备份记录）":"设备未连接／目标不可用")}\n恢复密钥：{(s.KeySavedAtUtc is null?"尚未另存，请单独保存":$"店主已确认另存 {Time(s.KeySavedAtUtc)}")}"));
        if(!s.ToolsReady)_body.Children.Add(Text("数据库备份工具尚未配置，请联系平台。此状态不代表已经具备可恢复的备份。"));
        if(s.Error is not null)_body.Children.Add(Text(s.Error));
        if(s.IsBusy)_body.Children.Add(Text($"正在执行：{s.ActiveOperation}。可离开此页，后台继续；本页会自动刷新。"));
        _body.Children.Add(Action("刷新备份状态","BackupRefresh",LoadAsync));
        _body.Children.Add(Action("立即备份","BackupRun",async()=>{_status=await Post<ShopBackupStatus>("/backup");Render();},s.ToolsReady&&!s.IsBusy));
        _body.Children.Add(Text("备份设置",true));
        var enabled=new Switch {IsToggled=s.Policy.Enabled,AutomationId="BackupEnabled"};
        _body.Children.Add(Text("启用自动备份（数据库所在主机运行时执行）"));_body.Children.Add(enabled);
        var intervals=new[]{15,30,60,180,1440};var interval=new Picker {Title="备份间隔",ItemsSource=intervals.Select(n=>$"每 {n} 分钟").ToArray(),SelectedIndex=Array.IndexOf(intervals,s.Policy.IntervalMinutes),AutomationId="BackupInterval"};
        _body.Children.Add(interval);
        var destinations=new[]{new BackupDestination("","仅本机备份（尚无外部副本）",true,null)}.Concat(s.Destinations).ToList();
        if(s.Policy.ExternalTargetId is {} selected&&!destinations.Any(d=>d.Id==selected))destinations.Add(new(selected,"先前的外部设备（当前未连接）",false,null));
        var destination=new Picker {Title="U盘／NAS／云备份",ItemsSource=destinations,ItemDisplayBinding=new Binding(nameof(BackupDestination.Name)),SelectedIndex=Math.Max(0,destinations.FindIndex(d=>d.Id==(s.Policy.ExternalTargetId??""))),AutomationId="BackupDestination"};
        _body.Children.Add(destination);
        _body.Children.Add(Text($"每小时副本保留 {s.Policy.HourlyRetentionDays} 天；每日副本保留 {s.Policy.DailyRetentionDays} 天。U盘请连接数据库所在主机；拔出后本机备份继续，重新插入后补传。外部副本不会自动删除，避免误删最后一份备份。"));
        _body.Children.Add(Action("保存备份设置","BackupSavePolicy",async()=>
        {
            var selected=destination.SelectedItem as BackupDestination;
            var policy=s.Policy with {Enabled=enabled.IsToggled,IntervalMinutes=interval.SelectedIndex>=0?intervals[interval.SelectedIndex]:60,ExternalTargetId=string.IsNullOrEmpty(selected?.Id)?null:selected.Id};
            _status=await service.RecoveryAsync<ShopBackupStatus,BackupPolicy>(_id,_direct,HttpMethod.Put,"/policy",policy,_life.Token);Render();
        }));
        _body.Children.Add(Text("存储与权限说明",true));
        _body.Children.Add(Text("本机归档及外部副本均加密，校验后复制；云连接只使用HTTPS。备份服务持有运行所需密钥，受授权的平台运维技术上仍可能接触数据，这不是平台不可解密的零知识托管。店主可导出恢复密钥；请与主机、备份U盘分开保管，勿发给客服或聊天。云服务费用、地域和保留条款须由店主确认，本程序不会自动购买服务。"));
        if(!s.IsPlatformAdministrator)
            _body.Children.Add(Action("另存恢复密钥","BackupSaveKey",async()=>
            {
                var export=await Get<RecoveryKeyExport>("/key");
                using var stream=new MemoryStream(Encoding.UTF8.GetBytes(export.Instructions+"\n\nShopId="+_id+"\nKey="+export.Key));
                var saved=await FileSaver.Default.SaveAsync($"街商汇-店铺{_id}-恢复密钥.txt",stream,_life.Token);
                if(saved.IsSuccessful){_status=await Post<ShopBackupStatus>("/key-saved");_message.Text="恢复密钥已另存，请与备份设备分开保管。";Render();}
            }));
        RenderCloud();
        _body.Children.Add(Text("已有备份",true));
        foreach(var backup in s.Backups.Take(10))
        {
            _body.Children.Add(Text($"{Time(backup.CreatedAtUtc)} · {backup.Bytes/1024d/1024d:0.00} MB\n恢复验证：{Time(backup.VerifiedAtUtc)} · 外部副本：{Time(backup.ExternalCopiedAtUtc)}{(backup.VerificationError is null?"":"\n"+backup.VerificationError)}"));
            _body.Children.Add(Action("隔离恢复验证（不切换营业库）","BackupVerify"+backup.Id,async()=>{_status=await Post<ShopBackupStatus>($"/backups/{backup.Id}/verify");Render();},!s.IsBusy));
        }
        RenderCases();
    }
    private void RenderCloud()
    {
        _body.Children.Add(Text("选择备份存储",true));
        _body.Children.Add(Text("可选平台托管云备份、平台推荐的第三方服务，或店主已有的服务。选择推荐服务仅填写接入信息，不会开户、购买或上传营业数据；店主确认接入后才启用。已有服务无需更换服务商。"));
        if(_status.PlatformStorageService is {} platform)
        {
            _body.Children.Add(Text(platform.Name,true));
            _body.Children.Add(Text($"服务说明：{platform.ServiceUrl}\n存放区域：{platform.RegionDescription}\n费用及承担方：{platform.CostDescription}\n数据与访问：{platform.PrivacyDescription}\n启用指导：{platform.SetupInstructions}"));
        }
        if((_status.StorageServices?.Count??0)==0)
            _body.Children.Add(Text("平台暂未发布第三方推荐清单。可接入已有S3兼容存储；平台托管项仅在平台实际配置服务后出现。"));
        foreach(var recommendation in _status.StorageServices??[])
        {
            var item=recommendation;
            _body.Children.Add(Text(item.Name,true));
            _body.Children.Add(Text($"服务说明：{item.ServiceUrl}\n存放区域：{item.RegionDescription}\n费用及承担方：{item.CostDescription}\n数据与访问：{item.PrivacyDescription}\n接入指导：{item.SetupInstructions}"));
            _body.Children.Add(Action("选择此服务，填写接入信息","BackupService"+item.Id,()=>
            {
                _cloud["ServiceName"]=item.Name;_cloud["Endpoint"]=item.Endpoint??"";_cloud["Region"]=item.Region??"";
                // Do not carry credentials from another service into the selected service.
                _cloud.Remove("AccessKey");_cloud.Remove("SecretKey");Render();return Task.CompletedTask;
            },!_status.IsPlatformAdministrator&&!_status.IsBusy));
        }
        _body.Children.Add(Text("接入店主已有第三方存储",true));
        _body.Children.Add(Text("使用支持S3接口的服务，填写店主已有的专用桶和访问凭据；其他服务可由平台配置为批准的NAS／挂载目录。接入前测试写入、读取及删除本程序生成的探测对象，不上传店铺数据。不同厂商兼容性以测试结果为准。推荐服务及价格由平台确认，不在此承诺免费或自动开通。"));
        var fields=new Dictionary<string,Entry>();
        foreach(var (key,title,secret) in new[]{("ServiceName","服务商／自定义名称",false),("Endpoint","HTTPS服务端点",false),("Region","区域",false),("Bucket","专用存储桶",false),("Prefix","本店备份前缀",false),("AccessKey","Access Key",true),("SecretKey","Secret Key",true)})
        {
            var entry=new Entry {Text=_cloud.GetValueOrDefault(key)??"",Placeholder=title,IsPassword=secret,AutomationId="BackupCloud"+key};
            entry.TextChanged+=(_,e)=>_cloud[key]=e.NewTextValue??"";fields[key]=entry;_body.Children.Add(entry);
        }
        _body.Children.Add(Action("测试接入并使用此存储","BackupCloudConnect",async()=>
        {
            var input=new CloudStorageInput(fields["ServiceName"].Text??"",fields["Endpoint"].Text??"",fields["Region"].Text??"",fields["Bucket"].Text??"",fields["Prefix"].Text??"",fields["AccessKey"].Text??"",fields["SecretKey"].Text??"");
            _status=await Post<ShopBackupStatus,CloudStorageInput>("/cloud",input);
            _cloud.Remove("AccessKey");_cloud.Remove("SecretKey");_message.Text="已通过接入测试并选择此存储，之后只上传本店加密备份。";Render();
        },!_status.IsPlatformAdministrator&&!_status.IsBusy));
    }
    private void RenderCases()
    {
        var s=_status;_body.Children.Add(Text("数据恢复与期初调整申请",true));
        _body.Children.Add(Text("平台审核与店主确认分开。批准申请不直接恢复或入账；恢复后先核对，再由平台复核开放营业。期初调整通过原有盘点、资金和凭证业务办理，申请不会重跑首次初始化。"));
        _body.Children.Add(Action("刷新申请进度","RecoveryRefresh",LoadAsync));
        var active=s.Cases.Any(c=>c.State is not ("Completed" or "Rejected" or "Cancelled"));
        if(active)_body.Children.Add(Text("本店已有未结束的申请，请在下方查看和处理，勿重复提交。"));
        if(!s.IsPlatformAdministrator)
        {
            var kind=new Picker {ItemsSource=new[]{"数据库损坏／误操作恢复","期初差异核对与调整"},SelectedIndex=0,AutomationId="RecoveryKind"};
            var backups=s.Backups.Where(b=>b.VerifiedAtUtc is not null&&b.VerificationError is null).ToArray();
            var backup=new Picker {Title="选择已验证的恢复备份",ItemsSource=backups.Select(b=>$"{b.CreatedAtUtc.ToLocalTime():yyyy-MM-dd HH:mm:ss} · {b.Bytes/1024d/1024d:0.00} MB · 已验证").ToArray(),SelectedIndex=backups.Length>0?0:-1,AutomationId="RecoveryBackup"};
            var reason=new Editor {Text=_reason,Placeholder="申请原因、涉及范围、需要恢复的时间点或调整依据",MaxLength=1000,AutoSize=EditorAutoSizeOption.TextChanges,MinimumHeightRequest=80,AutomationId="RecoveryReason"};
            reason.TextChanged+=(_,e)=>_reason=e.NewTextValue??"";
            _body.Children.Add(kind);_body.Children.Add(backup);_body.Children.Add(reason);
            _body.Children.Add(Action("提交平台审核申请","RecoverySubmit",async()=>
            {
                await Post<RecoveryCase,RecoverySubmission>("/cases",new(_submission,kind.SelectedIndex==1?"Adjustment":"Restore",backup.SelectedIndex>=0?backups[backup.SelectedIndex].Id:null,_reason));
                _submission=Guid.NewGuid();_reason="";_message.Text="申请已提交，等待平台审核。营业数据库尚未切换，原账务保持不变。";await LoadAsync();
            },!s.IsBusy&&!active));
        }
        var note=new Editor {Text=_note,Placeholder="本次处理依据／核对结果及关联单据",MaxLength=1000,AutoSize=EditorAutoSizeOption.TextChanges,MinimumHeightRequest=70,AutomationId="RecoveryDecisionNote"};
        note.TextChanged+=(_,e)=>_note=e.NewTextValue??"";_body.Children.Add(note);
        foreach(var item in s.Cases.OrderByDescending(c=>c.CreatedAtUtc))
        {
            _body.Children.Add(Text($"{(item.Kind=="Restore"?"数据库恢复":"期初调整")} · {StateText(item.State)} · v{item.Revision}\n{item.Reason}\n平台意见：{item.PlatformNote??"尚无"}\n核对结果：{item.ResultReference??"尚无"}",true));
            async Task Decide(string action)
            {await Post<RecoveryCase,RecoveryDecision>($"/cases/{item.Id}/decision",new(item.Revision,action,_note));_note="";await LoadAsync();}
            if(s.IsPlatformAdministrator&&item.State=="Submitted")
            {
                _body.Children.Add(Action("同意按此方案继续核对","RecoveryApprove"+item.Id,()=>Decide("approve")));
                _body.Children.Add(Action("退回／驳回","RecoveryReject"+item.Id,()=>Decide("reject")));
            }
            if(!s.IsPlatformAdministrator&&item.State=="Approved")
                _body.Children.Add(Action("店主确认本次方案","RecoveryConfirm"+item.Id,async()=>
                {if(await DisplayAlertAsync("确认本次方案","请核对平台意见与恢复目标。这不会直接切换或清空营业数据。","确认方案","返回"))await Decide("confirm");}));
            if(!s.IsPlatformAdministrator&&item.State is "Submitted" or "Approved")_body.Children.Add(Action("撤销申请","RecoveryCancel"+item.Id,()=>Decide("cancel")));
            if(s.IsPlatformAdministrator&&item.State=="OwnerConfirmed")
                _body.Children.Add(Action("准备隔离候选恢复","RecoveryPrepare"+item.Id,async()=>{_status=await Post<ShopBackupStatus,RecoveryDecision>($"/cases/{item.Id}/prepare",new(item.Revision,"prepare",_note));Render();},!s.IsBusy));
            if(s.IsPlatformAdministrator&&item.State=="ReadyForSwitch")
            {
                if(!s.FormalSwitchEnabled)_body.Children.Add(Text("当前环境未启用正式恢复切换，可继续查看隔离验证结果。"));
                _body.Children.Add(Action("正式切换至已验证的恢复库","RecoveryExecute"+item.Id,async()=>
                {if(await DisplayAlertAsync("正式恢复切换","这将暂停营业写入，隔离保留原库与附件，并切换至已验证的恢复库。切换后仍须核对才能恢复营业。","执行已确认的恢复","返回"))
                    {_status=await Post<ShopBackupStatus,RecoveryDecision>($"/cases/{item.Id}/execute",new(item.Revision,"execute",_note));Render();}},!s.IsBusy&&s.FormalSwitchEnabled));
            }
            if(!s.IsPlatformAdministrator&&item.State is "RestoredPendingReconciliation" or "AdjustmentInProgress")
                _body.Children.Add(Action("提交核对结果供平台复核","RecoveryResult"+item.Id,()=>Decide("submit-result")));
            if(s.IsPlatformAdministrator&&item.State=="ResultReview")
                _body.Children.Add(Action("复核完成并确认恢复营业","RecoveryComplete"+item.Id,async()=>
                {if(await DisplayAlertAsync("复核确认","请确认核对依据与关联单据真实完整。恢复场景将开放本店营业写入；不会重复初始化。","确认复核完成","返回"))await Decide("complete");}));
        }
    }
    private static string StateText(string state)=>state switch
    {"Submitted"=>"待平台审核","Approved"=>"平台同意，待店主确认","OwnerConfirmed"=>"待准备隔离恢复","ReadyForSwitch"=>"候选恢复已验证，待正式切换","Switching"=>"正在恢复切换","RestoredPendingReconciliation"=>"恢复完成，待店主核对","AdjustmentInProgress"=>"已确认调整方案，按原业务办理","ResultReview"=>"待平台复核结果","Completed"=>"已完成","Rejected"=>"已驳回","Cancelled"=>"已撤销",_=>"状态待核查"};
}
