using eShop.Platform.Finance;
using eShop.Shop.API;
using eShop.ClientApp.Services.Shops;

namespace eShop.ClientApp.Views;

public sealed class ShopFinancialServicesView:ShopFinancePage
{
    private readonly ShopRegistrationService service;
    public ShopFinancialServicesView(ShopRegistrationService service,IShopService direct)
        :base(service,direct,"shop-financial-services","财务服务",paginated:false){this.service=service;}
    protected override bool CompactWorkspace=>true;
    protected override bool RequiresFinanceRole=>false;
    protected override void ResetShop() { }
    protected override async Task LoadPageAsync(int page,CancellationToken ct)
    {
        if(CurrentOperationsShop is not {} shop)return;
        if(shop.Direct){Editor.Children.Add(Text("自托管店铺尚未接入平台财务顾问授权，请继续使用本店原有会计流程。"));return;}
        var cases=await service.FinancialServiceAsync<FinancialServiceCase[]>($"/shops/{shop.Id}",ct);
        var advisors=await service.FinancialServiceAsync<FinancialAdvisor[]>("/advisors",ct);ct.ThrowIfCancellationRequested();
        var intro=new VerticalStackLayout {Spacing=8,Children={Heading("财务顾问协助"),Text("期初核对、异常凭证与日常对账，可按事项请顾问指导。建议与账务操作分开，最终处理由店主确认。")}};
        intro.Children.Add(Text($"待授权 {cases.Count(c=>c.Grant is null&&c.State!="Closed")} · 待处理建议 {cases.Count(c=>c.State=="Guided")} · 已结束 {cases.Count(c=>c.State=="Closed")}","FinancialServiceSummary"));
        if(advisors.Length==0)intro.Children.Add(Text("平台尚未登记可用财务顾问。可先保存问题，待顾问登记后再选择人员、资料与期限。","FinancialServiceNoAdvisor"));
        Editor.Children.Add(Card(intro));
        var form=await CreateForm(shop,ct);
        form.IsVisible=cases.Length==0;
        Editor.Children.Add(Action("发起问题","FinancialServiceNew",_=>{form.IsVisible=!form.IsVisible;return Task.CompletedTask;}));
        Editor.Children.Add(form);
        Editor.Children.Add(Action("刷新事项","FinancialServiceRefresh",RefreshAsync));
        Editor.Children.Add(Heading("本店事项 · 最近50条"));
        if(cases.Length==0)Editor.Children.Add(Text("暂无咨询事项。顾问不会默认获得本店账目访问权限。"));
        foreach(var item in cases)Editor.Children.Add(await CaseCard(shop,item,advisors,ct));
    }
    private async Task<View> CreateForm(ShopOperationsTarget shop,CancellationToken ct)
    {
        var subject=new Entry {Placeholder="例如：期初核对与前账衔接",MaxLength=80,AutomationId="FinancialServiceSubject"};
        var question=new Editor {Placeholder="描述已经核实的事实、遇到的问题和期望得到的帮助。不要填写密码或密钥。",MaxLength=2000,MinimumHeightRequest=90,AutoSize=EditorAutoSizeOption.TextChanges,AutomationId="FinancialServiceQuestion"};
        var vouchers=FeatureVersion>=14?(await Get<ShopVoucherPage>("/accounting/vouchers?pageSize=50",ct)).Items:[];
        var voucher=new Picker {Title="关联凭证",ItemsSource=new[]{"不关联凭证（一般咨询）"}.Concat(vouchers.Select(v=>$"{v.VoucherNumber??"草稿"} · {v.VoucherDate}")).ToArray(),SelectedIndex=0,AutomationId="FinancialServiceVoucher"};
        var corrections=new Picker {Title="关联待复核更正申请",ItemsSource=new[]{"不关联更正申请"},SelectedIndex=0,AutomationId="FinancialServiceCorrection"};
        ShopVoucherCorrection[] reviews=[];
        voucher.SelectedIndexChanged+=async(_,_)=>await RunAsync(async token=>
        {
            reviews=[];corrections.ItemsSource=new[]{"不关联更正申请"};corrections.SelectedIndex=0;
            if(voucher.SelectedIndex>0)
            {
                reviews=(await Get<ShopVoucherCorrection[]>($"/accounting/vouchers/{vouchers[voucher.SelectedIndex-1].VoucherKey}/corrections",token)).Where(c=>c.State=="Submitted").ToArray();
                corrections.ItemsSource=new[]{"不关联更正申请"}.Concat(reviews.Select(c=>$"{c.PostingDate:yyyy-MM-dd} · {c.Reason}")).ToArray();
            }
        });
        var consent=new CheckBox {AutomationId="FinancialServiceConsent"};
        var consentRow=new HorizontalStackLayout {Children={consent,new Label {Text="将上述问题保存到平台财务服务；未授权顾问前仅本店店主可查看。",FontSize=12,VerticalOptions=LayoutOptions.Center}}};
        var id=Guid.NewGuid();
        var body=new VerticalStackLayout {Spacing=10,Children={Heading("发起咨询"),Field("问题标题",subject),Field("事实与问题",question),Field("本次关联资料",voucher),corrections,consentRow}};
        body.Children.Add(Action("保存问题（尚未授权）","FinancialServiceCreate",async token=>
        {
            if(!consent.IsChecked)throw new FormatException("请先确认问题将保存到平台财务服务。");
            if(string.IsNullOrWhiteSpace(subject.Text)||string.IsNullOrWhiteSpace(question.Text))throw new FormatException("请填写问题标题和事实描述。");
            await service.FinancialServiceAsync<FinancialServiceCase>($"/shops/{shop.Id}",token,
                new FinancialServiceCreate(id,subject.Text,question.Text,voucher.SelectedIndex>0?vouchers[voucher.SelectedIndex-1].VoucherKey:null,
                    corrections.SelectedIndex>0?reviews[corrections.SelectedIndex-1].CorrectionKey:null));
            await RefreshAsync(token);Message("问题已保存，尚未授权顾问；未修改账目。");
        }));
        return Card(body);
    }
    private async Task<View> CaseCard(ShopOperationsTarget shop,FinancialServiceCase item,FinancialAdvisor[] advisors,CancellationToken ct)
    {
        var body=new VerticalStackLayout {Spacing=10,Children={Heading(item.Subject),Text($"{State(item.State)} · {item.CreatedAt.ToLocalTime():yyyy-MM-dd HH:mm}"),Text(item.Question)}};
        if(item.Grant is {} current)body.Children.Add(Text($"顾问：{current.AdvisorName} · {(current.ExpiresAt>DateTimeOffset.UtcNow?"授权有效":"授权已到期")} · 截至 {current.ExpiresAt.ToLocalTime():yyyy-MM-dd HH:mm}\n凭证读取：{(current.ReadVoucher?"允许":"未授权")} · 原单文件 {current.DocumentKeys.Length}份 · 独立复核：{(current.AllowReview?"已单独授权":"未授权")}"));
        else body.Children.Add(Text("尚无有效顾问授权。"));
        foreach(var advice in item.Advice)
            body.Children.Add(Card(new VerticalStackLayout {Spacing=6,Children={Text($"{advice.AuthorName} · {advice.CreatedAt.ToLocalTime():MM-dd HH:mm}"),Text(advice.Text)}}));
        if(item.ReviewResult is not null)body.Children.Add(Text($"独立复核：{(item.ReviewResult=="Approved"?"通过，仍待店主另行确认入账":"退回核查")}；财务服务不会自动入账。"));
        if(item.State!="Closed")
        {
            var grantPanel=new VerticalStackLayout {Spacing=8,IsVisible=false};
            var advisor=new Picker {Title="选择平台登记的顾问",ItemsSource=advisors.Select(a=>$"{a.Name} · {a.Specialty}").ToArray(),IsEnabled=advisors.Length>0};
            var read=new CheckBox();var review=new CheckBox();var date=new DatePicker {Date=DateTime.Today.AddDays(7),MinimumDate=DateTime.Today.AddDays(1),MaximumDate=DateTime.Today.AddDays(29)};
            grantPanel.Children.Add(Field("本次顾问",advisor));
            grantPanel.Children.Add(CheckRow(read,"允许查看本次关联凭证（默认不授权）"));
            var docs=new List<(CheckBox Box,Guid Id)>();
            if(item.VoucherKey is {} key)
            {
                var original=await Get<ShopVoucherDetail>($"/accounting/vouchers/{key}",ct);
                foreach(var doc in original.Documents??[])
                {var box=new CheckBox();docs.Add((box,doc.DocumentKey));grantPanel.Children.Add(CheckRow(box,$"原单文件：{doc.FileName}"));}
            }
            read.IsEnabled=item.VoucherKey is not null;review.IsEnabled=item.CorrectionKey is not null;
            grantPanel.Children.Add(CheckRow(review,"单独允许独立复核所关联的更正申请（不含入账）"));
            grantPanel.Children.Add(Field("授权截至日期（当日零点）",date));
            grantPanel.Children.Add(Text("仅本事项生效，最多30天；随时可收回。提供本事项建议的顾问不能再复核本事项。"));
            var save=Action("确认本事项授权","FinancialServiceGrant",async token=>
            {
                if(advisor.SelectedIndex<0||date.Date is null)throw new FormatException("请选择顾问与有效期。");
                await service.FinancialServiceAsync<FinancialServiceCase>($"/shops/{shop.Id}/{item.Id}/grant",token,
                    new FinancialServiceGrantRequest(item.Version,advisors[advisor.SelectedIndex].PersonId,read.IsChecked,docs.Where(d=>d.Box.IsChecked).Select(d=>d.Id).ToArray(),review.IsChecked,new DateTimeOffset(date.Date.Value)));
                await RefreshAsync(token);Message("本事项授权已保存，未修改本店角色或账目。");
            });save.IsEnabled=advisors.Length>0;grantPanel.Children.Add(save);
            body.Children.Add(Action("选择顾问与授权范围","FinancialServiceGrantToggle",_=>{grantPanel.IsVisible=!grantPanel.IsVisible;return Task.CompletedTask;}));body.Children.Add(grantPanel);
            if(item.Grant is not null)body.Children.Add(Action("立即收回授权","FinancialServiceRevoke",token=>OwnerAction(shop,item,"revoke",token)));
            if(item.Advice.Length>0)body.Children.Add(Action("确认已阅建议（不改账）","FinancialServiceAcknowledge",token=>OwnerAction(shop,item,"acknowledge",token)));
            body.Children.Add(Action("结束事项并收回授权","FinancialServiceClose",token=>OwnerAction(shop,item,"close",token)));
        }
        var history=new VerticalStackLayout {Spacing=6,IsVisible=false};
        foreach(var e in item.Events)history.Children.Add(Text($"{e.CreatedAt.ToLocalTime():MM-dd HH:mm} · {e.Detail}"));
        body.Children.Add(Action("展开服务记录","FinancialServiceHistory",_=>{history.IsVisible=!history.IsVisible;return Task.CompletedTask;}));body.Children.Add(history);
        return Card(body);
    }
    private async Task OwnerAction(ShopOperationsTarget shop,FinancialServiceCase item,string action,CancellationToken ct)
    {await service.FinancialServiceAsync<FinancialServiceCase>($"/shops/{shop.Id}/{item.Id}/{action}",ct,new FinancialServiceVersion(item.Version));await RefreshAsync(ct);Message("事项已更新；未修改账目。");}
    internal static Border Card(View content)=>new() {Content=content,Padding=16,Margin=new Thickness(0,0,0,10),Stroke=Color.FromArgb("#DCE5E1"),StrokeShape=new Microsoft.Maui.Controls.Shapes.RoundRectangle {CornerRadius=10}};
    private static View CheckRow(CheckBox box,string text)=>new Grid {ColumnDefinitions=[new(GridLength.Auto),new(GridLength.Star)],Children={}}.WithCheck(box,text);
    internal static string State(string state)=>state switch {"AwaitingAdvisor"=>"待选择顾问","Authorized"=>"已授权，待指导","Guided"=>"已有顾问建议","Acknowledged"=>"店主已阅","Reviewed"=>"已独立复核","Closed"=>"已结束",_=>state};
}

internal static class FinancialServiceLayout
{
    internal static View WithCheck(this Grid grid,CheckBox box,string text)
    {grid.Add(box);grid.Add(new Label {Text=text,FontSize=13,VerticalOptions=LayoutOptions.Center},1);return grid;}
}
