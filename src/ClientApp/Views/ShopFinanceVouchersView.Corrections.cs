using eShop.ClientApp.Services.Shops;
using eShop.Platform.AI;
using eShop.Shop.API;
using Microsoft.Maui.Layouts;

namespace eShop.ClientApp.Views;

public sealed partial class ShopFinanceVouchersView
{
    private Action _closeCorrectionAi;
    private async Task<ShopVoucherCorrectionPolicy> CorrectionPolicyAsync(CancellationToken ct)
        =>await Get<ShopVoucherCorrectionPolicy>($"{Root}/voucher-corrections/policy",ct);
    private static string CorrectionModeName(string mode)=>mode switch {
        "OwnerSelf"=>"店主自主更正","Accountant"=>"本店会计独立复核","Advisor"=>"财务顾问独立复核",_=>"独立复核"};
    private async Task ShowCorrectionHistoryAsync(ShopVoucherDetail original,CancellationToken ct)
    {
        RenderVoucher(original);
        await AddCorrectionActionsAsync(original,ct);
        await ShowDetailAsync(ct);
    }
    private async Task AddCorrectionActionsAsync(ShopVoucherDetail original,CancellationToken ct)
    {
        var cases=await Get<ShopVoucherCorrection[]>($"{Root}/vouchers/{original.Header.VoucherKey}/corrections",ct);
        var policy=await CorrectionPolicyAsync(ct);
        ct.ThrowIfCancellationRequested();
        Detail.Children.Add(BusinessPageTypography.Section("前账科目审计更正"));
        Detail.Children.Add(Text(policy.Notice,"VoucherCorrectionPolicy"));
        Detail.Children.Add(Text("保留原凭证，写明原因、原单与科目依据。按本店配置办理，平台和店铺双重留痕；留痕不代表收费、扣费或平台认定账目正确。科目更正不重复收付款，也不代表期初已通过。"));
        if(CurrentHelpContext.WriteMode==1)
            Detail.Children.Add(Text("当前为开店核对模式：日常凭证写入暂停；此专项更正按本店流程办理，不会启用店铺。"));
        var permitted=Staff&&FeatureVersion>=14&&CurrentHelpContext.WriteMode!=2;
        if(permitted&&original.Header.Status==1&&!original.Header.IsReversal
            &&original.Header.SourceType is "Manual" or "ManualReceipt" or "ManualPayment"
            &&cases.All(c=>c.State=="Rejected"))
            Detail.Children.Add(Action("发起科目更正申请（不入账）","VoucherCorrectionNew",ct=>ShowCorrectionFormAsync(original,ct)));
        foreach(var item in cases)
        {
            var state=item.State switch {"AwaitingOwner"=>"待店主核对并确认（尚未入账）","Submitted"=>"待独立复核","Approved"=>"复核通过，待店主确认","Rejected"=>"已退回","Posted"=>"已入账",_=>item.State};
            Detail.Children.Add(new Border {Padding=12,Stroke=Colors.LightGray,Content=new Label {
                Text=$"{CorrectionModeName(item.ReviewMode)} · {state} · 更正日期 {item.PostingDate:yyyy-MM-dd}\n原因：{item.Reason}\n依据：{item.Evidence}\n申请 {item.CorrectionKey} · 版本 {item.Version}\n申请人 {item.SubmittedBy} · {item.SubmittedAtUtc.ToLocalTime():yyyy-MM-dd HH:mm}\n复核人 {item.ReviewedBy} · 意见：{item.ReviewNote}"}});
            foreach(var line in item.Lines)Detail.Children.Add(Text($"调整分录：{line.AccountCode} · 借 {line.Debit:N2} · 贷 {line.Credit:N2} · {line.AuxiliaryKey} · {line.Summary}"));
            if(permitted&&item.State=="Submitted"&&item.ReviewMode!="Advisor")
            {
                var note=new Entry {Placeholder="填写独立复核意见；申请人不能自行复核",MaxLength=500,AutomationId="VoucherCorrectionReviewNote"};
                Detail.Children.Add(Field("复核意见",note));
                foreach(var approve in new[]{true,false})
                {
                    var approved=approve;
                    Detail.Children.Add(Action(approved?"复核通过（不入账）":"退回更正申请",approved?"VoucherCorrectionApprove":"VoucherCorrectionReject",async token=>
                    {
                        var value=Clean(note)??throw new FormatException("请填写复核意见。");
                        await Post<ShopVoucherCorrectionReview,ShopVoucherCorrection>($"{Root}/voucher-corrections/{item.CorrectionKey}/review",new(item.Version,approved,value),null,token);
                        await ShowCorrectionHistoryAsync(original,token);
                        Message(approved?"复核已通过，尚未入账。":"申请已退回，原账未改变。");
                    }));
                }
            }
            if(permitted&&Role=="Owner"&&(item.State=="Approved"||item.State=="AwaitingOwner"&&!policy.HasAccountant&&!policy.HasAdvisorService))
                Detail.Children.Add(Action("店主确认更正入账","VoucherCorrectionPost",async token=>
                {
                    if(!await DisplayAlertAsync("确认科目更正入账",$"原凭证 {item.OriginalVoucherNumber}\n更正日期 {item.PostingDate:yyyy-MM-dd}\n{item.Reason}\n这会新增一张调整凭证，原凭证及资金流水保留。请核对上方分录、依据和适用的复核记录；平台留痕不代表收费。","确认更正入账","返回核对"))return;
                    await Post<ShopVoucherCorrectionPost,ShopVoucherCorrection>($"{Root}/voucher-corrections/{item.CorrectionKey}/post",new(item.Version),null,token);
                    await ShowCorrectionHistoryAsync(original,token);Message("更正凭证已生成，原凭证和资金流水未改动；须重新进行期初核验。");
                }));
            if(item.State=="Submitted"&&item.ReviewMode=="Advisor")
                Detail.Children.Add(Text("请到财务服务关联此凭证及更正申请，向顾问单独授予本事项复核权限；登记服务不等于全店授权。"));
            if(permitted&&Role=="Owner"&&item.State=="AwaitingOwner")
                Detail.Children.Add(Action("撤回自主更正记录（不改账）","VoucherCorrectionWithdraw",async token=>
                {
                    await Post<ShopVoucherCorrectionReview,ShopVoucherCorrection>($"{Root}/voucher-corrections/{item.CorrectionKey}/review",new(item.Version,false,"店主撤回，重新核对或按最新流程提交"),null,token);
                    await ShowCorrectionHistoryAsync(original,token);
                }));
            if(item.ResultVoucherKey is {} result)
                Detail.Children.Add(Action("查看关联更正凭证","VoucherCorrectionResult",async token=>
                {
                    var voucher=await Get<ShopVoucherDetail>($"{Root}/vouchers/{result}",token);
                    RenderVoucher(voucher);
                    Detail.Children.Add(Action("返回原凭证与审计记录","VoucherCorrectionReturn",ct=>ShowCorrectionHistoryAsync(original,ct)));
                    await ShowDetailAsync(token);
                }));
        }
    }
    private async Task ShowCorrectionFormAsync(ShopVoucherDetail original,CancellationToken ct)
    {
        var policy=await CorrectionPolicyAsync(ct);
        var accounts=await Get<ShopAccountingAccount[]>($"{Root}/accounts",ct);
        ct.ThrowIfCancellationRequested();
        _closeCorrectionAi?.Invoke();
        RenderVoucher(original,compactFinding:true);
        var formHeader=new Grid {ColumnDefinitions=[new(GridLength.Star),new(GridLength.Auto)],ColumnSpacing=10};
        formHeader.Add(BusinessPageTypography.Section("前账科目更正申请 · 尚未入账"));Detail.Children.Add(formHeader);
        Detail.Children.Add(Text("仅调整科目分类，不重复收付款。"));
        Detail.Children.Add(Text(policy.Notice,"VoucherCorrectionFormPolicy"));
        var modes=new List<string>();
        if(policy.HasAccountant)modes.Add("Accountant");
        if(policy.HasAdvisorService)modes.Add("Advisor");
        if(modes.Count==0)modes.Add(policy.DefaultMode);
        var route=new Picker {Title="更正流程",AutomationId="VoucherCorrectionMode",ItemsSource=modes.Select(CorrectionModeName).ToArray(),SelectedIndex=0};
        if(modes.Count>1)Detail.Children.Add(Field("选择复核方式",route));
        Detail.Children.Add(CorrectionHelp("业务说明","填写差额调整分录，不照抄整张原凭证；不得调整现金、银行、钱包科目。实际金额、收支或核销错误须回原业务处理。保存后按本店会计／顾问配置独立复核；无两者时由店主自主确认。最终入账需另行确认，不会因此正式启用。","VoucherCorrectionBusinessHelp"));
        var filledNotice=Text("AI 建议已填入，尚未提交。请核对更新字段。","VoucherCorrectionFilledNotice");
        filledNotice.IsVisible=false;Detail.Children.Add(filledNotice);
        var date=new DatePicker {Date=DateTime.UtcNow.AddHours(8).Date,MaximumDate=DateTime.UtcNow.AddHours(8).Date,AutomationId="VoucherCorrectionDate"};
        var reason=new Entry {MaxLength=500,Placeholder="原科目为何不正确，按什么业务性质更正",AutomationId="VoucherCorrectionReason"};
        var evidence=new Editor {MaxLength=1000,AutoSize=EditorAutoSizeOption.TextChanges,Placeholder="原单据／核查记录引用、发生日期、业务性质和科目依据",AutomationId="VoucherCorrectionEvidence"};
        Border Frame(View content)=>new() {Content=content,Padding=8,Stroke=Colors.Transparent};
        var dateFrame=Frame(CorrectionField("更正记账日期",date,"请选择已建立的开放期间。不得用改日期绕过已结账期间。","VoucherCorrectionDateHelp"));
        var reasonFrame=Frame(CorrectionField("更正原因",reason,"说明原科目为何与实际业务不符，以及拟改入科目的依据。例：投入资本误记为客户回款。","VoucherCorrectionReasonHelp"));
        var evidenceFrame=Frame(CorrectionField("核查依据",evidence,"记录原单、发生日期及核查结果；操作员陈述与已独立复核事实分开。AI 不会自动读取原单图片。","VoucherCorrectionEvidenceHelp"));
        Detail.Children.Add(dateFrame);Detail.Children.Add(reasonFrame);Detail.Children.Add(evidenceFrame);
        var rows=new VerticalStackLayout {Spacing=12};var lines=new List<JournalLine>();
        var lineNumber=0;
        void Add(ShopAccountingOpeningLine initial=null)
        {
            var number=++lineNumber;
            var line=new JournalLine(accounts,false,initial,(label,input)=>CorrectionField(label,input,label switch {
                "科目"=>"选择本店启用的明细科目。纯科目重分类不得包含现金、银行、钱包科目。",
                "借方" or "贷方"=>"每行只填一个方向的正数，最多四位小数；全部调整分录借贷合计须相等。",
                "辅助项"=>"仅在原业务要求辅助核算时填写；不要在此填写密码或其他无关内容。",
                _=>"简述本条差额分录的用途，例如冲回原应收账款或记入实收资本。"
            },$"VoucherCorrectionLine{number}{label}Help"));lines.Add(line);rows.Children.Add(line.Layout);
            line.Layout.Children.Add(Action("移除调整分录","VoucherCorrectionRemoveLine",ct=>{lines.Remove(line);rows.Children.Remove(line.Layout);return Task.CompletedTask;}));
        }
        Add();Add();var rowsFrame=Frame(rows);Detail.Children.Add(rowsFrame);
        var highlightVersion=0;
        async Task HighlightAsync(CancellationToken token)
        {
            var version=++highlightVersion;
            foreach(var frame in new[]{dateFrame,reasonFrame,evidenceFrame,rowsFrame})
            {frame.BackgroundColor=Color.FromArgb("#FFFBEB");frame.Stroke=Color.FromArgb("#F59E0B");}
            filledNotice.IsVisible=true;
            await ScrollToPageContentAsync(dateFrame);
            _=ClearAsync();
            async Task ClearAsync()
            {
                try{await Task.Delay(TimeSpan.FromSeconds(10),token);}
                catch(OperationCanceledException){return;}
                if(version!=highlightVersion)return;
                foreach(var frame in new[]{dateFrame,reasonFrame,evidenceFrame,rowsFrame})
                {frame.BackgroundColor=Colors.Transparent;frame.Stroke=Colors.Transparent;}
            }
        }
        formHeader.Add(VoucherCorrectionAi(original,accounts,ct,async (draft,token)=>
        {
            var fresh=await Get<ShopVoucherDetail>($"{Root}/vouchers/{original.Header.VoucherKey}",token);
            token.ThrowIfCancellationRequested();
            if(ShopRegistrationService.OperationFingerprint(original with {Finding=null,FundSource=null,Documents=null})
                !=ShopRegistrationService.OperationFingerprint(fresh with {Finding=null,FundSource=null,Documents=null}))
                throw new FormatException("原凭证已变化，请重新打开并生成建议，未填入任何字段。");
            if(!DateOnly.TryParseExact(draft.PostingDate,"yyyy-MM-dd",System.Globalization.CultureInfo.InvariantCulture,System.Globalization.DateTimeStyles.None,out var selected))
                throw new FormatException("建议日期无效。");
            var period=await Get<ShopAccountingPeriod>($"{Root}/periods/{selected.Year}/{selected.Month}",token);
            token.ThrowIfCancellationRequested();
            if(period.Status!=0)throw new FormatException("建议期间已结账，请重新生成草稿，未填入。");
            var mapped=draft.Lines.Select(l=>new {Line=l,Account=accounts.SingleOrDefault(a=>a.AccountCode==l.AccountCode&&a.IsActive&&a.IsLeaf)
                ??throw new FormatException("建议科目已不可选，请刷新后重新生成。")}).ToArray();
            if(!await DisplayAlertAsync("填入 AI 更正草稿",$"日期：{draft.PostingDate}\n原因：{draft.Reason}\n共{draft.Lines.Length}条差额分录。\n将替换更正日期、原因、依据及分录；只填入当前表单，不保存、不提交、不入账。","填入草稿","保留原输入"))return false;
            token.ThrowIfCancellationRequested();
            date.Date=selected.ToDateTime(TimeOnly.MinValue);reason.Text=draft.Reason;evidence.Text=draft.Evidence;
            rows.Children.Clear();lines.Clear();
            foreach(var row in mapped)Add(new(row.Account.Id,row.Line.Debit,row.Line.Credit,AuxiliaryKey:null,Note:row.Line.Summary));
            Message("AI 建议已填入当前更正表单，尚未保存或提交；请核对原单、科目和金额后再保存更正记录。");
            return true;
        },HighlightAsync),1,0);
        Detail.Children.Add(Action("增加调整分录","VoucherCorrectionAddLine",ct=>{Add();return Task.CompletedTask;}));
        var key=Guid.NewGuid();
        Detail.Children.Add(Action(policy.DefaultMode=="OwnerSelf"?"保存自主更正记录（不入账）":"提交独立复核（不入账）","VoucherCorrectionSubmit",async token=>
        {
            if(date.Date is not DateTime selected)throw new FormatException("请选择更正日期。");
            var input=new ShopVoucherCorrectionSubmit(key,original.Header.VoucherKey,DateOnly.FromDateTime(selected),Clean(reason)??"",evidence.Text?.Trim()??"",lines.Select(l=>l.Voucher()).ToArray(),modes[Math.Max(route.SelectedIndex,0)]);
            await Post<ShopVoucherCorrectionSubmit,ShopVoucherCorrection>($"{Root}/voucher-corrections",input,null,token);
            await ShowCorrectionHistoryAsync(original,token);Message("更正记录已保存，尚未入账；请按本店流程核对。原凭证、资金及期初状态未改变。");
        }));
        Detail.Children.Add(Action("取消申请，返回原凭证","VoucherCorrectionCancel",ct=>ShowCorrectionHistoryAsync(original,ct)));
        await ShowDetailAsync(ct);
    }

    private View VoucherCorrectionAi(ShopVoucherDetail original,ShopAccountingAccount[] accounts,CancellationToken parentCt,
        Func<VoucherAiDraft,CancellationToken,Task<bool>> apply,Func<CancellationToken,Task> afterApply)
    {
        var body=new VerticalStackLayout {Spacing=12};
        var question=new Editor {Placeholder="用自然语言描述已核实的事实：款项性质、金额、发生日期、原资金账户是否正确、有哪些原单依据。信息不全时 AI 会先追问。",
            MaxLength=500,MinimumHeightRequest=88,AutoSize=EditorAutoSizeOption.TextChanges,AutomationId="VoucherCorrectionAiQuestion"};
        var status=Text("描述事实后生成建议，核对后可填入更正草稿；不会直接提交或入账。","VoucherCorrectionAiStatus");
        var answer=new VerticalStackLayout {Spacing=9,AutomationId="VoucherCorrectionAiAnswer"};
        var usage=new Label {Text="用量计入本店后台费用，未自动扣费",FontSize=11,TextColor=Color.FromArgb("#64748B"),MaxLines=1,
            LineBreakMode=LineBreakMode.TailTruncation,AutomationId="VoucherCorrectionAiUsage"};
        var request=Guid.NewGuid();var lastQuestion="";var regenerate=false;var asking=false;
        VoucherAiDraft suggestion=null;var analysedShop=CurrentOperationsShop;var answeredText="";
        VoucherCorrectionAiDialog dialog=null;CancellationTokenSource popupLifetime=null;CancellationTokenSource activeRequest=null;
        void Closed(){dialog=null;popupLifetime?.Cancel();popupLifetime?.Dispose();popupLifetime=null;}
        void Close(){dialog?.Close();}
        _closeCorrectionAi=Close;
        body.Children.Add(Text($"{CurrentOperationsShop?.Name} · 原凭证 {original.Header.VoucherNumber} · 科目更正"));
        body.Children.Add(CorrectionHelp("发送内容说明","读取本凭证的科目、金额、时间与性质线索，并发送你在此输入的描述；不自动发送原单说明原文、图片、PDF、往来方或业务表单内容。","VoucherCorrectionAiPrivacy"));
        var generate=new AiQuestionComposer(question,"VoucherCorrectionAiAsk");
        generate.StopRequested+=(_,_)=>activeRequest?.Cancel();
        body.Children.Add(generate);
        body.Children.Add(status);body.Children.Add(answer);
        var fill=new Button {Text="预览并填入表单",IsVisible=false,AutomationId="VoucherCorrectionAiApply"};
        question.TextChanged+=(_,_)=>fill.IsEnabled=!asking&&suggestion is not null&&question.Text?.Trim()==answeredText;
        generate.SubmitRequested+=async(_,_)=>
        {
            if(asking||popupLifetime is null)return;
            if(CurrentOperationsShop is not {} shop)return;
            if(shop.Direct){status.Text="自托管店铺尚未接入 AI 授权代理，请依据平台规则人工核对。未调用模型。";return;}
            var text=question.Text?.Trim()??"";
            if(string.IsNullOrWhiteSpace(text)){status.Text="请先用自然语言说明已核实的业务事实。";return;}
            if(text!=lastQuestion||regenerate){request=Guid.NewGuid();lastQuestion=text;regenerate=false;}
            var pending=CancellationTokenSource.CreateLinkedTokenSource(popupLifetime.Token);
            activeRequest=pending;var ct=pending.Token;
            asking=true;generate.IsBusy=true;fill.IsVisible=false;suggestion=null;generate.ActionHint=null;
            status.Text="正在依据平台规则核查本凭证…";answer.Children.Clear();
            try
            {
                var result=await _voucherAi.AskOpeningAiAsync(shop.Id,new(request,"voucher-correction",text,VoucherKey:original.Header.VoucherKey),ct);
                ct.ThrowIfCancellationRequested();if(CurrentOperationsShop!=shop)return;
                status.Text=result.Source=="Model"?"AI 建议 · 请核实依据后由会计处理":"平台规则帮助 · 本次非模型回答";
                answer.Children.Add(AiGuidancePresentation.Conclusion(result.Advice,"VoucherCorrectionAiConclusion"));
                AddSection("重点核对",result.Checks);
                // Use the validated draft for debit/credit instructions so model prose cannot contradict the fields being filled.
                AddSection("建议步骤",result.SuggestedVoucher is {} validated
                    ?validated.Lines.Select(line=>$"核对 {line.AccountCode} {accounts.FirstOrDefault(a=>a.AccountCode==line.AccountCode)?.Name}：借方 {line.Debit:N4}，贷方 {line.Credit:N4}。")
                        .Append("核对下方草稿后填入表单；保存记录、适用的独立复核和确认入账仍须分别办理。").ToArray()
                    :result.Steps);
                AddSection("请你确认",result.Questions);
                if(!string.IsNullOrWhiteSpace(result.DraftNotice))answer.Children.Add(Text(result.DraftNotice));
                if(result.Usage is not null&&result.SuggestedVoucher is null&&result.Questions.Length==0)
                {regenerate=true;generate.ActionHint="重新生成草稿（重新计量）";}
                if(result.SuggestedVoucher is {} draft)
                {
                    AddSection("待填入的更正草稿",[$"记账日期：{draft.PostingDate}",$"更正原因：{draft.Reason}",$"核查依据：{draft.Evidence}"]);
                    foreach(var line in draft.Lines)answer.Children.Add(Text($"{line.AccountCode} {accounts.FirstOrDefault(a=>a.AccountCode==line.AccountCode)?.Name} · 借 {line.Debit:N4} · 贷 {line.Credit:N4} · {line.Summary}"));
                    suggestion=draft;analysedShop=shop;answeredText=text;fill.IsVisible=true;
                }
                var rules=new VerticalStackLayout {Spacing=6,IsVisible=false};
                rules.Children.Add(Text($"规则版本：{result.RulesVersion}"));
                foreach(var rule in result.Rules)rules.Children.Add(Text($"[{rule.Id}] {rule.Title}\n{rule.Text}\n依据：{rule.Source}"));
                var toggle=new Button {Text=$"查看规则依据（{result.Rules.Length}条）",AutomationId="VoucherCorrectionAiRules",HorizontalOptions=LayoutOptions.Start};
                toggle.Clicked+=(_,_)=>rules.IsVisible=!rules.IsVisible;answer.Children.Add(toggle);
                answer.Children.Add(rules);
                usage.Text=result.Usage is {} tokens?$"本次 {tokens.InputTokens+tokens.OutputTokens:N0} Token · 预估 ¥{result.EstimatedCost:0.000000} · 未扣费"
                    :result.EstimatedCost is null?"用量待对账 · 未扣费":"未调用模型 · 未扣费";
                ToolTipProperties.SetText(usage,result.Notice);
            }
            catch(OperationCanceledException)when(ct.IsCancellationRequested)
            {status.Text="已停止等待，本次后台分析可能仍会完成。";usage.Text="本次用量可能仍会记录，请查看后台费用 · 未扣费";}
            catch(ShopOperationsRequestException error){status.Text=error.Message;usage.Text="未完成分析，用量见本店后台费用 · 未扣费";}
            catch(Exception){status.Text="AI 分析暂不可用，可继续填写业务表单；用量状态请查看本店后台费用。";}
            finally{activeRequest=null;pending.Dispose();asking=false;generate.IsBusy=false;fill.IsEnabled=suggestion is not null&&question.Text?.Trim()==answeredText;}
            void AddSection(string title,string[] items)
            {
                if(items.Length==0)return;
                answer.Children.Add(BusinessPageTypography.Section(title));
                foreach(var item in items)answer.Children.Add(Text(item));
            }
        };
        fill.Clicked+=async(_,_)=>
        {
            if(asking||suggestion is null||popupLifetime is null)return;
            if(CurrentOperationsShop!=analysedShop||question.Text?.Trim()!=answeredText){status.Text="事实或店铺已变化，请重新生成建议。";return;}
            var token=popupLifetime.Token;fill.IsEnabled=false;generate.IsEnabled=false;asking=true;
            try
            {
                if(await apply(suggestion,token)){Close();await afterApply(parentCt);}
            }
            catch(OperationCanceledException)when(token.IsCancellationRequested){}
            catch(Exception error)when(error is ShopOperationsRequestException or FormatException){status.Text=error.Message;}
            catch(Exception){status.Text="填入暂未完成，请核对表单字段；没有提交更正。";}
            finally{asking=false;generate.IsEnabled=true;fill.IsEnabled=suggestion is not null&&question.Text?.Trim()==answeredText;}
        };
        var close=new Button {Text="×",AutomationId="VoucherCorrectionAiClose",WidthRequest=40,FontSize=22};close.Clicked+=(_,_)=>Close();
        var header=new Grid {ColumnDefinitions=[new(GridLength.Star),new(GridLength.Auto)]};header.Add(BusinessPageTypography.Title("AI 辅助填写"));header.Add(close,1,0);
        var footer=new FlexLayout {Direction=FlexDirection.Row,Wrap=FlexWrap.Wrap,Children={fill},IsVisible=false};
        fill.PropertyChanged+=(_,e)=>{if(e.PropertyName==IsVisibleProperty.PropertyName)footer.IsVisible=fill.IsVisible;};
        var panel=new Grid {Padding=16,RowSpacing=10,RowDefinitions=[new(GridLength.Auto),new(GridLength.Star),new(GridLength.Auto),new(GridLength.Auto)]};
        panel.Add(header);panel.Add(new ScrollView {Content=body},0,1);panel.Add(footer,0,2);panel.Add(usage,0,3);
        var icon=Action("AI","VoucherCorrectionAiToggle",_=>
        {
            if(dialog is null)
            {
                parentCt.ThrowIfCancellationRequested();popupLifetime=CancellationTokenSource.CreateLinkedTokenSource(parentCt);
                dialog=new VoucherCorrectionAiDialog(PageSurface,panel,Closed,parentCt);
            }
            return Task.CompletedTask;
        });
        icon.WidthRequest=38;icon.HeightRequest=34;icon.MinimumHeightRequest=34;icon.Padding=0;icon.FontSize=13;icon.FontAttributes=FontAttributes.Bold;
        icon.CornerRadius=17;icon.VerticalOptions=LayoutOptions.Center;
        ToolTipProperties.SetText(icon,"描述事实，辅助填写");SemanticProperties.SetDescription(icon,"AI 辅助填写科目更正草稿");
        return icon;
    }

    private static View CorrectionHelp(string caption,string text,string id)
    {
        var help=new Label {Text=text,FontSize=12,IsVisible=false,Margin=new Thickness(4,4),LineBreakMode=LineBreakMode.WordWrap};
        var toggle=new Button {Text=$"ⓘ {caption}",AutomationId=id,FontSize=12,Padding=new Thickness(6,2),MinimumHeightRequest=28,HorizontalOptions=LayoutOptions.Start};
        toggle.Clicked+=(_,_)=>help.IsVisible=!help.IsVisible;
        return new VerticalStackLayout {Spacing=2,Children={toggle,help}};
    }

    private static View CorrectionField(string caption,View input,string text,string id)
    {
        var help=new Label {Text=text,FontSize=12,IsVisible=false,LineBreakMode=LineBreakMode.WordWrap,Margin=new Thickness(4,3)};
        var toggle=new Button {Text="ⓘ",AutomationId=id,FontSize=12,Padding=0,WidthRequest=28,HeightRequest=26,MinimumHeightRequest=26};
        toggle.Clicked+=(_,_)=>help.IsVisible=!help.IsVisible;
        ToolTipProperties.SetText(toggle,$"查看{caption}填写说明");SemanticProperties.SetDescription(toggle,$"{caption}填写帮助");
        var label=new Grid {ColumnDefinitions=[new(GridLength.Auto),new(GridLength.Auto)],ColumnSpacing=4};
        label.Add(new Label {Text=caption,VerticalOptions=LayoutOptions.Center});label.Add(toggle,1,0);
        return new VerticalStackLayout {Spacing=4,Children={label,help,input}};
    }
}
