using eShop.ClientApp.Services.Shops;
using eShop.Platform.AI;

namespace eShop.ClientApp.Views;

public sealed partial class ShopInventoryOpeningView
{
    private readonly ShopRegistrationService _aiGuidance;
    private string AiFieldKey(string label)
    {
        if(label.Contains("日期")&&_step==0)return "date";
        if(label.Contains("仓库")&&_step==0)return "warehouse";
        if(label.Contains("实存数量"))return "quantity";
        if(label.Contains("成本单价"))return "cost";
        if(_step==2)return "orders";
        if(_step==3)return "funds";
        if(_step==4)return "balances";
        if(_step==5)return "other";
        return "equity";
    }
    private async Task ShowOpeningAiAsync(string field,string caption,View input,CancellationToken ct)
    {
        if(CurrentOperationsShop is not {} shop)return;
        var question=new Editor {Text=$"{caption}应该如何填写和核对？",Placeholder="输入问题，或补充已核实的业务事实",MaxLength=500,AutoSize=EditorAutoSizeOption.TextChanges,MinimumHeightRequest=65,AutomationId="OpeningAiQuestion"};
        // Only date/amount/type fields are sent automatically, never party or original-document fields.
        var current=field is "date" or "quantity" or "cost" or "funds" or "equity"
            ?input is Entry entry?entry.Text:input is DatePicker date?date.Date?.ToString("yyyy-MM-dd"):null:null;
        var answer=Text("模型会先读取平台已发布规则和本店已保存草稿汇总；当前字段可能尚未保存。不会自动修改、批准、入账或启用。","OpeningAiAnswer");
        var guidance=new VerticalStackLayout {Spacing=14,AutomationId="OpeningAiStructuredAnswer"};
        var usage=new Label {Text="仅供参考，不自动扣费",AutomationId="OpeningAiCallUsage",FontSize=11,
            TextColor=Color.FromArgb("#64748B"),MaxLines=1,LineBreakMode=LineBreakMode.TailTruncation};
        var sources=new VerticalStackLayout {Spacing=5};
        var rows=new VerticalStackLayout {Spacing=10};OpeningAiDialog dialog=null;
        var close=new Button {Text="关闭",HorizontalOptions=LayoutOptions.End};close.Clicked+=(_,_)=>dialog.Close();
        rows.Children.Add(close);rows.Children.Add(Heading($"AI 指导 · {caption}"));
        rows.Children.Add(Text("仅发送本店授权汇总、当前问题及数值／日期字段；不自动发送照片、往来方或原单据编号。"));
        var composer=new AiQuestionComposer(question,"OpeningAiAsk");
        rows.Children.Add(composer);rows.Children.Add(answer);rows.Children.Add(guidance);rows.Children.Add(sources);
        var popupLifetime=CancellationTokenSource.CreateLinkedTokenSource(ct);
        CancellationTokenSource activeRequest=null;
        composer.StopRequested+=(_,_)=>activeRequest?.Cancel();
        var requestId=Guid.NewGuid();var fingerprint="";
        composer.SubmitRequested+=async(_,_)=>
        {
            if(activeRequest is not null||popupLifetime.IsCancellationRequested)return;
            var pending=CancellationTokenSource.CreateLinkedTokenSource(popupLifetime.Token);
            activeRequest=pending;composer.IsBusy=true;
            var requestCt=pending.Token;
            try
            {
                if(shop.Direct){answer.Text="自托管店铺的 AI 授权代理尚未接入，请使用现有字段帮助；未调用模型。";return;}
                var key=$"{field}\n{question.Text}\n{current}";
                if(fingerprint!=key){requestId=Guid.NewGuid();fingerprint=key;}
                answer.Text="正在读取平台规则并核对本店上下文…";
                guidance.Children.Clear();sources.Children.Clear();
                usage.Text="正在分析…";
                var response=await _aiGuidance.AskOpeningAiAsync(shop.Id,new(requestId,field,question.Text??"",current),requestCt);
                requestCt.ThrowIfCancellationRequested();
                answer.Text=response.Source=="Model"?"AI 建议 · 请人工核对后再操作":"平台规则帮助 · 本次非模型回答";
                RenderOpeningAiGuidance(guidance,response);
                usage.Text=response.Usage is {} tokens
                    ?$"本次 {tokens.InputTokens+tokens.OutputTokens:N0} Token · 预估 ¥{response.EstimatedCost:0.000000} · 未扣费"
                    :response.EstimatedCost is null?"本次用量待对账 · 未扣费":"未调用模型 · 未扣费";
                ToolTipProperties.SetText(usage,response.Notice+" 详细用量见经营后台 → 财务管理 → 后台费用。");
                var ruleDetails=new VerticalStackLayout {Spacing=8,IsVisible=false};
                ruleDetails.Children.Add(Text($"规则版本：{response.RulesVersion}"));
                foreach(var rule in response.Rules)ruleDetails.Children.Add(Text($"[{rule.Id}] {rule.Title}\n{rule.Text}\n依据：{rule.Source}"));
                var ruleToggle=new Button {Text=$"查看规则依据（{response.Rules.Length}条）",AutomationId="OpeningAiRuleToggle",FontSize=12,HorizontalOptions=LayoutOptions.Start};
                ruleToggle.Clicked+=(_,_)=>{ruleDetails.IsVisible=!ruleDetails.IsVisible;ruleToggle.Text=ruleDetails.IsVisible?"收起规则依据":$"查看规则依据（{response.Rules.Length}条）";};
                sources.Children.Add(ruleToggle);sources.Children.Add(ruleDetails);
            }
            catch(OperationCanceledException)when(requestCt.IsCancellationRequested)
            {answer.Text="已停止等待，本次后台分析可能仍会完成。";usage.Text="本次用量可能仍会记录，请查看后台费用 · 未扣费";}
            catch(ShopOperationsRequestException error){answer.Text=error.Message;usage.Text="用量见后台费用 · 未扣费";}
            catch(Exception){answer.Text="AI 指导暂不可用，可继续使用原有字段帮助；请稍后查看用量状态，不要连续重复提交。";usage.Text="用量见后台费用 · 未扣费";}
            finally{activeRequest=null;pending.Dispose();composer.IsBusy=false;}
        };
        var panel=new Grid {Padding=18,RowSpacing=10,RowDefinitions=[new(GridLength.Star),new(GridLength.Auto)]};
        panel.Add(new ScrollView {Content=rows});panel.Add(usage,0,1);
        dialog=new OpeningAiDialog(PageSurface,panel,ct,()=>{popupLifetime.Cancel();popupLifetime.Dispose();});
        await Task.CompletedTask;
    }

    private static void RenderOpeningAiGuidance(VerticalStackLayout target,OpeningAiAnswer response)
    {
        target.Children.Add(AiGuidancePresentation.Conclusion(response.Advice,"OpeningAiConclusion"));
        AddSection("重点核对",response.Checks,false);
        AddSection("建议步骤",response.Steps,true);
        AddSection("请你确认",response.Questions,true);

        void AddSection(string title,string[] items,bool numbered)
        {
            if(items is not {Length:>0})return;
            var section=new VerticalStackLayout {Spacing=8};section.Children.Add(SectionTitle(title));
            for(var i=0;i<items.Length;i++)
            {
                var row=new Grid {ColumnDefinitions=[new(GridLength.Auto),new(GridLength.Star)],ColumnSpacing=10};
                var marker=Text(numbered?$"{i+1}.":"•");marker.FontAttributes=FontAttributes.Bold;marker.VerticalOptions=LayoutOptions.Start;
                row.Add(marker);row.Add(Text(items[i]),1,0);section.Children.Add(row);
            }
            target.Children.Add(section);
        }
        static Label SectionTitle(string value)
        {
            var label=Text(value);label.FontSize=14;label.FontAttributes=FontAttributes.Bold;
            SemanticProperties.SetHeadingLevel(label,SemanticHeadingLevel.Level2);return label;
        }
    }
}
