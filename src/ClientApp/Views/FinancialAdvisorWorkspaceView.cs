using eShop.ClientApp.Services.Shops;
using eShop.Platform.Finance;
using eShop.Shop.API;

namespace eShop.ClientApp.Views;

public class FinancialAdvisorWorkspaceView:ContentPageBase
{
    private readonly ShopRegistrationService _service;
    private readonly VerticalStackLayout _body=new() {Spacing=12,Padding=20};
    private readonly Label _message=new() {FontSize=13};
    private CancellationTokenSource _scope=new();
    private bool _busy;
    public FinancialAdvisorWorkspaceView(ShopRegistrationService service)
    {_service=service;Title="财务顾问工作台";Content=new ScrollView {Content=_body};TaskPageNavigation.Attach(this);}
    protected override async void OnAppearing()
    {base.OnAppearing();_scope.Dispose();_scope=new();await Run(Load);}
    protected override void OnDisappearing(){_scope.Cancel();base.OnDisappearing();}
    private Button Action(string text,Func<CancellationToken,Task> action)
    {var button=new Button {Text=text,HorizontalOptions=LayoutOptions.Start};button.Clicked+=async(_,_)=>await Run(action);return button;}
    private async Task Run(Func<CancellationToken,Task> action)
    {
        if(_busy)return;_busy=true;var ct=_scope.Token;
        try{_message.Text="";await action(ct);}
        catch(OperationCanceledException)when(ct.IsCancellationRequested){}
        catch(ShopOperationsRequestException e){_message.Text=e.Message;}
        catch(Exception){_message.Text="服务暂不可用，请刷新后重试。";}
        finally{_busy=false;}
    }
    private async Task Load(CancellationToken ct)
    {
        _body.Children.Clear();_body.Children.Add(_message);_body.Children.Add(Action("刷新授权事项",Load));
        var items=await _service.FinancialServiceAsync<FinancialServiceCase[]>("/inbox",ct);ct.ThrowIfCancellationRequested();
        _body.Children.Add(new Label {Text="仅显示店主明确授权且未到期的事项。提供指导不改账；独立复核不入账。",FontSize=13});
        if(items.Length==0)_body.Children.Add(new Label {Text="暂无有效授权事项。"});
        foreach(var item in items)
        {
            var body=new VerticalStackLayout {Spacing=10,Children={new Label {Text=$"{item.ShopName} · {item.Subject}",FontSize=18,FontAttributes=FontAttributes.Bold},new Label {Text=item.Question},new Label {Text=$"授权截至 {item.Grant!.ExpiresAt.ToLocalTime():yyyy-MM-dd HH:mm}"}}};
            var material=new VerticalStackLayout {Spacing=8};
            body.Children.Add(Action("读取本事项授权资料",async token=>
            {
                material.Children.Clear();
                var facts=await _service.FinancialServiceAsync<FinancialServiceMaterial>($"/cases/{item.Id}/material",token);token.ThrowIfCancellationRequested();
                if(facts.Voucher is {} voucher)
                {
                    material.Children.Add(new Label {Text=$"{voucher.Header.VoucherNumber} · {voucher.Header.VoucherDate} · 借 {voucher.Header.TotalDebit:N4} · 贷 {voucher.Header.TotalCredit:N4}"});
                    if(voucher.FundSource is {} fund)material.Children.Add(new Label {Text=$"原单说明：{fund.Remark??"未填写"} · 发生 {fund.OccurredOnUtc.ToLocalTime():yyyy-MM-dd HH:mm}"});
                    foreach(var line in voucher.Lines)material.Children.Add(new Label {Text=$"{line.AccountCode} {line.AccountName} · 借 {line.Debit:N4} · 贷 {line.Credit:N4}"});
                }
                else material.Children.Add(new Label {Text="本次仅授权咨询描述，未授权读取凭证。"});
                foreach(var key in item.Grant.DocumentKeys)
                    material.Children.Add(Action("查看授权原单",async documentToken=>
                    {
                        var file=await _service.FinancialServiceAsync<ShopVoucherDocumentUpload>($"/cases/{item.Id}/documents/{key}",documentToken);
                        documentToken.ThrowIfCancellationRequested();
                        var path=Path.Combine(FileSystem.CacheDirectory,$"financial-service-{key:N}"+(file.ContentType=="application/pdf"?".pdf":file.ContentType=="image/png"?".png":".jpg"));
                        await File.WriteAllBytesAsync(path,file.Data,documentToken);
                        await Launcher.Default.OpenAsync(new OpenFileRequest(file.FileName,new ReadOnlyFile(path)));
                    }));
                if(facts.Correction is {} correction)
                {
                    material.Children.Add(new Label {Text=$"待核查申请：{correction.Reason}\n依据：{correction.Evidence}\n状态：{correction.State}"});
                    foreach(var line in correction.Lines)material.Children.Add(new Label {Text=$"{line.AccountCode} · 借 {line.Debit:N4} · 贷 {line.Credit:N4} · {line.Summary}"});
                    if(correction.State=="Submitted"&&!item.Advice.Any(a=>a.AuthorId==item.Grant.AdvisorId))
                    {
                        var note=new Editor {Placeholder="填写独立复核依据与意见",MaxLength=400,MinimumHeightRequest=70};material.Children.Add(note);
                        foreach(var approve in new[]{true,false})
                        {
                            var approved=approve;
                            material.Children.Add(Action(approved?"复核通过（不入账）":"退回核查",async reviewToken=>
                            {
                                await _service.FinancialServiceAsync<FinancialServiceCase>($"/cases/{item.Id}/review",reviewToken,new FinancialServiceReviewRequest(item.Version,correction.Version,approved,note.Text??""));
                                await Load(reviewToken);_message.Text="复核意见已记录，未入账，未启用店铺。";
                            }));
                        }
                    }
                    else material.Children.Add(new Label {Text="已提供本事项建议或申请已处理时，不在此执行复核。"});
                }
            }));body.Children.Add(material);
            foreach(var advice in item.Advice)body.Children.Add(new Label {Text=$"{advice.AuthorName}：{advice.Text}"});
            var text=new Editor {Placeholder="先写结论，再写依据、风险和建议步骤；请区分已核实事实与待确认事项。",MaxLength=3000,MinimumHeightRequest=90};
            body.Children.Add(text);body.Children.Add(Action("保存指导意见（不改账）",async token=>
            {await _service.FinancialServiceAsync<FinancialServiceCase>($"/cases/{item.Id}/advice",token,new FinancialServiceAdviceRequest(item.Version,text.Text??""));await Load(token);_message.Text="指导意见已保存，未修改店铺账目。";}));
            _body.Children.Add(ShopFinancialServicesView.Card(body));
        }
    }
}

public sealed class FinancialAdvisorDirectoryView:ContentPageBase
{
    private readonly ShopRegistrationService _service;
    public FinancialAdvisorDirectoryView(ShopRegistrationService service)
    {
        _service=service;Title="财务顾问登记";
        var username=new Entry {Placeholder="已注册账号的用户名"};var name=new Entry {Placeholder="顾问对外显示名称"};var specialty=new Entry {Placeholder="专长，例如期初核对、零售对账"};var active=new CheckBox {IsChecked=true};var message=new Label();
        var button=new Button {Text="保存顾问登记",HorizontalOptions=LayoutOptions.Start};
        (string User, string Name, string Specialty, bool Active) Snapshot() => (username.Text??"",name.Text??"",specialty.Text??"",active.IsChecked);
        var saved = Snapshot();
        button.Clicked+=async(_,_)=>
        {
            button.IsEnabled=false;
            try
            {
                var result=await _service.FinancialServiceAsync<FinancialAdvisor>("/advisors",CancellationToken.None,new FinancialAdvisorRegistration(username.Text??"",name.Text??"",specialty.Text??"",active.IsChecked),HttpMethod.Put);
                message.Text=$"{result.Name}：{(result.Active?"已登记；仍须店主按事项授权":"已停用，停止后续事项访问")}。";
                saved = Snapshot();
            }
            catch(ShopOperationsRequestException e){message.Text=e.Message;}
            catch(Exception){message.Text="保存失败，请检查连接后重试。";}
            finally{button.IsEnabled=true;}
        };
        Content=new ScrollView {Content=new VerticalStackLayout {Padding=20,Spacing=12,Children={new Label {Text="仅平台管理员可登记或停用。顾问登记不会授予任何店铺的默认财务权限。"},username,name,specialty,new Grid {ColumnDefinitions=[new(GridLength.Auto),new(GridLength.Star)]}.WithCheck(active,"启用顾问资格"),button,message}}};
        TaskPageNavigation.Attach(this, fallback:"//Main/PlatformMaintenance", fullscreen:false, mayLeave:async()=>
        {
            if (!button.IsEnabled) throw new InvalidOperationException("登记正在保存，请稍后再返回。");
            return saved == Snapshot() || await DisplayAlertAsync("登记尚未保存", "是否离开并放弃本次未保存修改？", "离开", "继续填写");
        });
        AdminNavigationHost.WrapChild(this,"financial-advisors");
    }
}
