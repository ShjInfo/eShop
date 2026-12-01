using System.Globalization;
using eShop.ClientApp.Services.Shops;
using eShop.Shop.API;

namespace eShop.ClientApp.Views;

public sealed partial class ShopInventoryOpeningView
{
    private bool _showBridge;
    private ShopOpeningBridgeReport _bridgeReport;
    private async Task ShowOpeningBridgeAsync(CancellationToken ct)
    {
        CaptureDraft();
        if(_dirty){Message("请先明确保存当前草稿，再核对存量衔接；本次没有自动保存。");return;}
        _bridgeReport=await Get<ShopOpeningBridgeReport>($"/inventory/opening/bridge?openingDate={_draft.OpeningDate:yyyy-MM-dd}",ct);
        ct.ThrowIfCancellationRequested();_showOpeningScan=false;_showBridge=true;RenderWizard();await ScrollToPageStartAsync();
    }
    private static ShopOpeningFinance BridgeDisplayFinance(ShopOpeningDraft draft)
    {
        var f=draft.Finance;if(f is null||draft.Bridge is not {} confirmation)return f;
        var values=confirmation.Input.Funds.ToDictionary(x=>x.AccountId);
        return f with {Funds=f.Funds.Select(x=>x with {Amount=values[x.AccountId].CutoffActual,Confirmed=true}).ToArray(),
            FundsConfirmed=true,NoFunds=values.Values.All(x=>x.CutoffActual==0),Equity=confirmation.Input.OpeningEquity,EquityConfirmed=true};
    }
    private void RenderBridgeFunds(VerticalStackLayout content)
    {
        var c=_draft.Bridge;
        content.Children.Add(Text("本店已确认存量衔接，以下为切点余额；期初后的收付款仍保留在原流水中，不重复补录。"));
        foreach(var f in _draft.Finance.Funds)
        {
            var input=c.Input.Funds.Single(x=>x.AccountId==f.AccountId);
            content.Children.Add(Text($"{f.Name} · 切点实际余额 {input.CutoffActual:N2} · 核对时当前实际余额 {input.CurrentActual:N2}"));
        }
        content.Children.Add(Action("重新核对存量衔接","OpeningBridgeRecheck",ShowOpeningBridgeAsync));
        NextFinance(content,"下一步：核对往来款项",4);
    }
    private void RenderBridgePanel()
    {
        if(_bridgeReport is not {} report)return;
        // One overview AI entry already exists in the wizard header. Do not attach an unrelated
        // step's field guidance, or send unsaved reconciliation evidence as a model instruction.
        View BridgeField(string label,View input)=>new VerticalStackLayout {Spacing=5,Children={OpeningCaption(label),input}};
        var content=new VerticalStackLayout {Spacing=12};
        content.Children.Add(Heading("存量业务衔接"));
        content.Children.Add(Text($"切点 {report.OpeningDate:yyyy-MM-dd} · 已保存草稿 v{report.DraftRevision}。先核原单与科目，再核对切点余额和后续业务。"));
        content.Children.Add(OpeningCaption("只读预览不保存输入；确认衔接只保存核对依据，不更正凭证、不调整资金、不正式启用。"));
        var issues=new VerticalStackLayout {Spacing=6,AutomationId="OpeningBridgeIssues"};
        var actionIssues=new VerticalStackLayout {Spacing=6,AutomationId="OpeningBridgeActionIssues"};
        var actionStatus=BusinessPageTypography.Body("请先核对预览；通过后再单独确认衔接。","OpeningBridgeActionStatus");
        void ShowIssues(ShopOpeningBridgeReport result)
        {
            issues.Children.Clear();actionIssues.Children.Clear();
            void Add(string message){issues.Children.Add(BusinessPageTypography.Body("• "+message));actionIssues.Children.Add(BusinessPageTypography.Body("• "+message));}
            foreach(var problem in result.Blockers)Add(problem);
            if(result.EquityDifference is {} difference&&difference!=0)
                Add($"切点净资产已填 {result.ConfirmedOpeningEquity:N2}，按当前切点项目核对参考 {result.ExpectedOpeningEquity:N2}，差额 {difference:N2}。请核实切点归属后填写，不要为凑平直接照抄参考值。");
            if(result.Eligible)Add("衔接核对通过，尚未保存；请再次点击确认，并核对确认弹窗。");
        }
        ShowIssues(report);content.Children.Add(OpeningPanel(issues,"#FFFCF5","#EEE1C6"));
        content.Children.Add(Text($"资金流水 {report.FundTransactionCount} 笔 · 已过账凭证 {report.PostedVoucherCount} 张；原凭证与更正凭证不能计为两次收款。"));
        foreach(var v in report.Vouchers.Take(12))
        {
            var note=v.NatureNeedsCheck&&!v.HasPostedCorrection?"需核实收款性质并更正科目":v.HasPostedCorrection?"已有关联科目更正":"待核实原业务与账户";
            content.Children.Add(Text($"{v.Number} · {v.Date:yyyy-MM-dd} · {v.Amount:N2} · {note} · 原单资料 {v.DocumentCount} 份"));
        }
        content.Children.Add(Action("查看凭证与科目更正","OpeningBridgeVouchers",async ct=>
        {
            var shop=CurrentOperationsShop;var root=Shell.Current.CurrentItem.CurrentItem.CurrentItem.Route;
            await Shell.Current.GoToAsync($"//Main/{root}/ShopFinanceVouchers?section=shop-finance-vouchers&shopId={shop.Id}&direct={shop.Direct.ToString().ToLowerInvariant()}");
        }));
        content.Children.Add(Text("逐账户核对：切点实际余额 ＋ 后续收入 − 后续支出 ＝ 当前实际余额。切点账内值只供参考，空白不表示零。"));
        Button confirm=null;var previewReady=false;var editRevision=0;
        void UpdateConfirm()
        {
            if(confirm is null)return;
            confirm.IsEnabled=Role=="Owner";
            confirm.Opacity=confirm.IsEnabled?1:0.45;
            confirm.Text=previewReady?"确认衔接记录（不启用）":"先核对衔接，再确认（不启用）";
        }
        void Changed()
        {
            editRevision++;previewReady=false;actionIssues.Children.Clear();
            actionStatus.Text="填写已变化，请重新核对预览。点击下方核对按钮只检查，不会保存或改账。";
            UpdateConfirm();
        }
        var entries=new Dictionary<long,(Entry Cutoff,Entry Current)>();
        foreach(var f in report.Funds)
        {
            var cutoff=new Entry {Text=f.CutoffActual?.ToString("0.####",CultureInfo.InvariantCulture),Keyboard=Keyboard.Numeric,
                Placeholder=$"账内切点 {f.RecordedBefore:N2}，请核实后填写",AutomationId=$"OpeningBridgeCutoff{f.AccountId}"};
            var current=new Entry {Text=f.CurrentActual?.ToString("0.####",CultureInfo.InvariantCulture),Keyboard=Keyboard.Numeric,
                Placeholder=$"当前账内 {f.RecordedCurrent:N2}，请核实后填写",AutomationId=$"OpeningBridgeCurrent{f.AccountId}"};
            var math=Text("余额待填写，尚未核对",$"OpeningBridgeDifference{f.AccountId}");
            void Update()
            {
                try
                {
                    var a=ParseDraftNumber(cutoff);var b=ParseDraftNumber(current);
                    math.Text=a.HasValue&&b.HasValue?$"应有当前余额 {a.Value+f.IncomeAfter-f.ExpenseAfter:N2} · 核对差额 {b.Value-(a.Value+f.IncomeAfter-f.ExpenseAfter):N2} · 拟补切点资金 {a.Value-f.RecordedBefore:N2}（确认衔接不入账）":"余额待填写，尚未核对";
                }
                catch(FormatException){math.Text="请检查余额格式";}
                Changed();
            }
            cutoff.TextChanged+=(_,_)=>Update();current.TextChanged+=(_,_)=>Update();entries[f.AccountId]=(cutoff,current);
            var box=new VerticalStackLayout {Spacing=8,Children={Heading(f.Name),
                OpeningCaption($"账内切点 {f.RecordedBefore:N2} · 后续收入 {f.IncomeAfter:N2} · 后续支出 {f.ExpenseAfter:N2} · 当前账内 {f.RecordedCurrent:N2}"),
                Pair(BridgeField("切点实际余额",cutoff),BridgeField("当前实际余额",current)),math}};
            content.Children.Add(OpeningPanel(box));
        }
        content.Children.Add(Text($"已保存库存成本 {report.StockCost:N2} · 非资金净资产 {report.NonFundNetAssets:N2}\n切点净资产参考 {report.ExpectedOpeningEquity:N2} · 原草稿净资产 {report.DraftEquity:N2}","OpeningBridgeEquityReference"));
        content.Children.Add(OpeningCaption("参考值假设库存、往来及费用均属于切点，且未填的切点资金暂按账内值展示；不是核查结论，不会自动填入。"));
        var equity=new Entry {Text=report.Confirmation?.Input.OpeningEquity?.ToString("0.####",CultureInfo.InvariantCulture),Keyboard=Keyboard.Numeric,
            Placeholder="核实切点资产减负债后填写，可为负数",AutomationId="OpeningBridgeEquity"};
        equity.TextChanged+=(_,_)=>Changed();content.Children.Add(BridgeField("切点实际净资产",equity));
        var source=new CheckBox {IsChecked=report.Confirmation?.Input.SourceBusinessConfirmed??false,AutomationId="OpeningBridgeSourceConfirmed"};
        var cutoffFacts=new CheckBox {IsChecked=report.Confirmation?.Input.CutoffFactsConfirmed??false,AutomationId="OpeningBridgeCutoffConfirmed"};
        source.CheckedChanged+=(_,_)=>Changed();cutoffFacts.CheckedChanged+=(_,_)=>Changed();
        content.Children.Add(new HorizontalStackLayout {Spacing=8,Children={source,Text("已核实原单、资金实际账户及业务性质；必要的科目更正已完成")}});
        content.Children.Add(new HorizontalStackLayout {Spacing=8,Children={cutoffFacts,Text("库存、往来、欠费等均已核实为切点余额，未重复计入期初后业务")}});
        var evidence=new Editor {Text=report.Confirmation?.Input.Evidence,MaxLength=1000,AutoSize=EditorAutoSizeOption.TextChanges,
            Placeholder="记录原单、切点盘点、账户及科目核对依据，不要填写密码或密钥",AutomationId="OpeningBridgeEvidence"};
        evidence.TextChanged+=(_,_)=>Changed();content.Children.Add(BridgeField("衔接核查依据",evidence));
        ShopOpeningBridgeRequest Read()
        {
            decimal? value=null;
            if(!string.IsNullOrWhiteSpace(equity.Text))
            {
                if(!decimal.TryParse(equity.Text,NumberStyles.Number,CultureInfo.InvariantCulture,out var parsed)||decimal.Round(parsed,4)!=parsed)
                    throw new FormatException("净资产最多四位小数，可为负数。");
                value=parsed;
            }
            return new(report.DraftRevision,new(report.BusinessFingerprint,report.DraftFingerprint,
                entries.Select(x=>new ShopOpeningBridgeFundInput(x.Key,ParseDraftNumber(x.Value.Cutoff),ParseDraftNumber(x.Value.Current))).ToArray(),
                value,cutoffFacts.IsChecked,source.IsChecked,evidence.Text?.Trim()??""));
        }
        content.Children.Add(OpeningPanel(new VerticalStackLayout {Spacing=8,Children={actionStatus,actionIssues}},"#FFFCF5","#EEE1C6"));
        async Task PreviewAndExplain(CancellationToken ct)
        {
            previewReady=false;UpdateConfirm();
            actionStatus.Text="正在只读核对衔接，请稍候…";
            var submittedRevision=editRevision;
            try
            {
                var result=await Post<ShopOpeningBridgeRequest,ShopOpeningBridgeReport>("/inventory/opening/bridge/preview",Read(),null,ct);
                ct.ThrowIfCancellationRequested();
                if(submittedRevision!=editRevision)
                {actionStatus.Text="核对期间填写发生变化，结果未采用；请按当前内容重新核对。";return;}
                ShowIssues(result);previewReady=result.Eligible;
                actionStatus.Text=result.Eligible?"预览核对通过，尚未保存。请再次点击确认。":"预览未通过，原因如下；没有保存或改账。";
                Message(actionStatus.Text);
            }
            catch(Exception error)when(error is FormatException or ShopOperationsRequestException)
            {
                actionIssues.Children.Clear();actionIssues.Children.Add(BusinessPageTypography.Body(error.Message));
                actionStatus.Text="预览未完成，请核对下方提示后重试；本次没有确认衔接。";
                Message(actionStatus.Text);
            }
            catch(OperationCanceledException)when(ct.IsCancellationRequested){throw;}
            catch
            {actionStatus.Text="暂时无法完成只读核对，请重试；没有确认衔接。";throw;}
            finally{UpdateConfirm();}
        }
        content.Children.Add(Action("只读核对衔接预览","OpeningBridgePreview",PreviewAndExplain));
        confirm=Action("确认衔接记录（不启用）","OpeningBridgeConfirm",async ct=>
        {
            if(!previewReady){await PreviewAndExplain(ct);return;}
            var confirmedRevision=editRevision;
            if(!await DisplayAlertAsync("确认存量衔接记录","将保存已核对的切点余额、后续业务口径及依据，并由平台与店铺留痕。不会改凭证、调整资金或正式启用；后续修改草稿或账目须重新核对。","确认记录","返回核对"))return;
            if(!previewReady||confirmedRevision!=editRevision)
            {actionStatus.Text="填写已变化，请重新预览核对，未确认衔接。";return;}
            actionStatus.Text="正在保存衔接记录，请稍候…";
            try{await Post<ShopOpeningBridgeRequest,ShopOpeningBridgeReport>("/inventory/opening/bridge/confirm",Read(),null,ct);}
            catch(OperationCanceledException)when(ct.IsCancellationRequested){throw;}
            catch(Exception error)
            {
                actionStatus.Text="未收到完整确认结果，请先核对记录；需要重试时保留原输入，不要重复另办。";
                actionIssues.Children.Clear();
                if(error is ShopOperationsRequestException or FormatException)actionIssues.Children.Add(BusinessPageTypography.Body(error.Message));
                throw;
            }
            actionStatus.Text="衔接记录已保存，正在刷新本店核对结果。";
            try
            {
                _draft=await Get<ShopOpeningDraft>("/inventory/opening/draft",ct);
                _openingScan=await Get<ShopOpeningScan>("/inventory/opening/scan",ct);
            }
            catch(OperationCanceledException)when(ct.IsCancellationRequested){throw;}
            catch
            {actionStatus.Text="衔接记录已保存，但页面刷新未完成。请重新打开向导查看记录，无需再次确认。";throw;}
            _showBridge=false;_showOpeningScan=true;RenderWizard();Message("存量衔接记录已保存，账目及资金未变，尚未正式启用。");
        });UpdateConfirm();content.Children.Add(confirm);
        if(Role!="Owner")actionStatus.Text="仅本店店主可以确认；请先核对角色权限。";
        content.Children.Add(Action("返回期初步骤","OpeningBridgeReturn",async ct=>
        {_showBridge=false;RenderWizard();await ScrollToPageStartAsync();}));
        PolishOpeningInputs(content);Editor.Children.Add(content);
    }
}
