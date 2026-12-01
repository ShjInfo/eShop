using eShop.Shop.API;

namespace eShop.ClientApp.Views;

public sealed partial class ShopInventoryOpeningView
{
    private ShopOpeningScan _openingScan;
    private bool _showOpeningScan=true;
    private View _activeOpeningCard;
    private bool ScanReady=>_openingScan is {BlocksActivation:false}&&_draft is not null&&
        _openingScan.OpeningDate==_draft.OpeningDate&&_openingScan.DraftRevision==_draft.Revision;
    private async Task RescanOpeningAsync(CancellationToken ct)
    {
        CaptureDraft(); // Keep local inputs; a scan never saves them or includes them as confirmed data.
        _openingScan=await Get<ShopOpeningScan>($"/inventory/opening/scan?openingDate={_draft.OpeningDate:yyyy-MM-dd}",ct);
        ct.ThrowIfCancellationRequested();_showOpeningScan=true;_preview=null;_wizardAck=false;
        RenderWizard();await ScrollToPageStartAsync();
    }
    private void RenderOpeningScan()
    {
        if(_openingScan is not {} scan)return;
        var blockers=scan.Issues.Count(i=>i.Severity=="Blocker");
        var pending=scan.Issues.Count(i=>i.Severity=="Confirm");
        var passed=scan.Issues.Count(i=>i.Severity=="Pass");
        var route=scan.Path switch {"ExistingBusiness"=>"已有业务：先核查并衔接历史账目","HistoricalBalances"=>"已有前账：先核对切点余额","Completed"=>"已启用：查看历史记录",_=>"新店：按步骤填写期初"};
        var summary=new VerticalStackLayout {Spacing=10};
        var scanActions=new HorizontalStackLayout {Spacing=8};
        if(!_showOpeningScan)
            scanActions.Children.Add(OpeningTool("查看问题","OpeningShowScan","查看问题与账目摘要",async ct=>
            {CaptureDraft();_showOpeningScan=true;RenderWizard();await ScrollToPageStartAsync();}));
        scanActions.Children.Add(OpeningTool("重新扫描","OpeningRescan","重新扫描本店账目（只读，不改账）",RescanOpeningAsync));
        summary.Children.Add(OpeningHeader(Heading(_showOpeningScan?"先扫描本店账目":"本店账目扫描"),scanActions));
        if(_showOpeningScan)summary.Children.Add(Text(route,"OpeningScanPath"));
        var counts=new FlexLayout {Wrap=Microsoft.Maui.Layouts.FlexWrap.Wrap,AutomationId="OpeningScanCounts"};
        counts.Children.Add(OpeningStatus($"{blockers} 项需处理","#9A5B13","#FFF4DF"));
        counts.Children.Add(OpeningStatus($"{pending} 项待确认","#46617B","#EDF3FA"));
        counts.Children.Add(OpeningStatus($"{passed} 项已通过","#287054","#EAF6F0"));
        summary.Children.Add(counts);
        if(_showOpeningScan)
        {
            summary.Children.Add(OpeningCaption($"切点 {scan.OpeningDate:yyyy-MM-dd} · 草稿 v{scan.DraftRevision} · 扫描于 {scan.ScannedAtUtc.ToLocalTime():HH:mm:ss}"));
            summary.Children.Add(OpeningCaption("只读检查，不保存输入、不改账、不启用；不调用 AI、不产生用量。"));
        }
        if(!_showOpeningScan)
        {
            if(scan.BlocksActivation)summary.Children.Add(Text("仍有未解决的启用限制；可以补全草稿，不能正式启用。"));
            else if(!ScanReady)summary.Children.Add(Text("日期或草稿已变化，正式启用前需重新扫描。"));
        }
        Editor.Children.Add(OpeningPanel(summary,"#F5F9F8","#DCE8E3"));
        if(!_showOpeningScan)return;
        foreach(var severity in new[]{"Blocker","Confirm"})
        {
            var found=scan.Issues.Where(i=>i.Severity==severity).ToArray();if(found.Length==0)continue;
            var groupTitle=OpeningCaption(severity=="Blocker"?"需要先处理":"需要你确认");
            groupTitle.Margin=new Thickness(2,12,0,0);Editor.Children.Add(groupTitle);
            foreach(var issue in found)
            {
                var body=new VerticalStackLayout {Spacing=10};body.Children.Add(Heading(issue.Title));body.Children.Add(Text(issue.Description));
                var next=Action(issue.Action switch {"Vouchers"=>"查看凭证与更正","Management"=>"查看期初管理","Bridge"=>"核对存量业务衔接",_=>$"核对第 {issue.Step+1} 步"},
                    $"OpeningScanAction{issue.Code}",ct=>FollowOpeningIssueAsync(issue,ct));
                next.HorizontalOptions=LayoutOptions.Start;body.Children.Add(next);
                var border=OpeningPanel(body,severity=="Blocker"?"#FFFCF5":"#FFFFFF",severity=="Blocker"?"#EEE1C6":"#E2E8F0");
                Editor.Children.Add(border);
            }
        }
        var facts=new VerticalStackLayout {Spacing=10};
        facts.Children.Add(Text($"本店{scan.ProductCount}项实物商品 · {scan.OpenOrderCount}笔未完成订单\n期初前{scan.BeforeVoucherCount}张、期初后{scan.AfterVoucherCount}张已过账／红冲凭证"));
        facts.Children.Add(Text("资金按北京时间切点拆分；下面是账内流水推算，切点前记录为0不代表实际期初余额已确认。"));
        foreach(var fund in scan.Funds)
            facts.Children.Add(Text($"{fund.Name}{(fund.Active?"":"（已停用）")}\n切点前账内余额 {fund.RecordedBefore:N2} ＋ 后续收入 {fund.IncomeAfter:N2} － 后续支出 {fund.ExpenseAfter:N2} ＝ 当前账内余额 {fund.CurrentBalance:N2}",$"OpeningScanFund{fund.AccountId}"));
        foreach(var voucher in scan.Vouchers.GroupBy(v=>v.VoucherKey))
        {
            var head=voucher.First();facts.Children.Add(Text($"凭证 {head.Number} · {head.Date:yyyy-MM-dd} · {head.Memo}"));
            foreach(var entry in voucher)facts.Children.Add(Text($"{entry.AccountCode} {entry.AccountName} · 借 {entry.Debit:N2} · 贷 {entry.Credit:N2}"));
        }
        facts.Children.Add(Text("凭证明细仅展示最近10张；问题计数按全部记录检查，一张凭证的多条分录不会重复计数。"));
        Fold("查看资金与最近凭证摘要","OpeningScanFacts",facts);
        var checks=new VerticalStackLayout {Spacing=8};
        foreach(var issue in scan.Issues.Where(i=>i.Severity=="Pass"))checks.Children.Add(Text($"✓ {issue.Title}\n{issue.Description}"));
        Fold($"查看{passed}项检查通过结果","OpeningScanPassed",checks);
        Editor.Children.Add(Action("继续补全期初草稿（不启用）","OpeningContinueDraft",async ct=>
        {_showOpeningScan=false;_step=0;RenderWizard();await ScrollToPageStartAsync();}));

        void Fold(string label,string id,VerticalStackLayout content)
        {
            content.IsVisible=false;
            var toggle=new Button {Text=label,AutomationId=id};
            toggle.Clicked+=(_,_)=>{content.IsVisible=!content.IsVisible;toggle.Text=content.IsVisible?"收起"+label:label;};
            Editor.Children.Add(toggle);Editor.Children.Add(content);
        }
    }
    private async Task FollowOpeningIssueAsync(ShopOpeningScanIssue issue,CancellationToken ct)
    {
        if(issue.Action=="Bridge"){await ShowOpeningBridgeAsync(ct);return;}
        if(issue.Action is "Vouchers" or "Management")
        {
            var shop=CurrentOperationsShop;var root=Shell.Current.CurrentItem.CurrentItem.CurrentItem.Route;
            var route=issue.Action=="Vouchers"?"ShopFinanceVouchers?section=shop-finance-vouchers&":"ShopOpeningManagement?";
            await Shell.Current.GoToAsync($"//Main/{root}/{route}shopId={shop.Id}&direct={shop.Direct.ToString().ToLowerInvariant()}");return;
        }
        _showOpeningScan=false;_step=issue.Step;RenderWizard();
        if(_activeOpeningCard is not null)await ScrollToMeasuredContentAsync(_activeOpeningCard,ct);
    }
    private async Task PreviewOpeningWithScanAsync(CancellationToken token)
    {
        CaptureDraft();
            if(_openingScan is {BlocksActivation:true})
            {_showOpeningScan=true;RenderWizard();Message("请先按扫描结果处理启用限制；草稿输入仍保留，未改账。");await ScrollToPageStartAsync();return;}
            if(_dirty||!_draft.SavedAtUtc.HasValue)await SaveDraftAsync(token);
            _openingScan=await Get<ShopOpeningScan>($"/inventory/opening/scan?openingDate={_draft.OpeningDate:yyyy-MM-dd}",token);
            if(!ScanReady){_showOpeningScan=true;RenderWizard();Message("账目已有变化，请按最新扫描结果核对。");await ScrollToPageStartAsync();return;}
            _preview=await Post<ShopOpeningRequest,ShopOpeningResult>("/inventory/opening/draft/preview",new(true,_draft.WarehouseCode,_draft.Revision),null,token);
            _wizardAck=false;RenderWizard();
    }
}
