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
        var question=new Editor {Text=$"{caption}应该如何填写和核对？",MaxLength=500,AutoSize=EditorAutoSizeOption.TextChanges,MinimumHeightRequest=65,AutomationId="OpeningAiQuestion"};
        // Only date/amount/type fields are sent automatically, never party or original-document fields.
        var current=field is "date" or "quantity" or "cost" or "funds" or "equity"
            ?input is Entry entry?entry.Text:input is DatePicker date?date.Date?.ToString("yyyy-MM-dd"):null:null;
        var answer=Text("模型会先读取平台已发布规则和本店已保存草稿汇总；当前字段可能尚未保存。不会自动修改、批准、入账或启用。","OpeningAiAnswer");
        var usage=Text("","OpeningAiCallUsage");var sources=new VerticalStackLayout {Spacing=5};
        var rows=new VerticalStackLayout {Spacing=10};OpeningAiDialog dialog=null;
        var close=new Button {Text="关闭",HorizontalOptions=LayoutOptions.End};close.Clicked+=(_,_)=>dialog.Close();
        rows.Children.Add(close);rows.Children.Add(Heading($"AI 指导 · {caption}"));
        rows.Children.Add(Text("仅发送本店授权汇总、当前问题及数值／日期字段；不自动发送照片、往来方或原单据编号。"));
        rows.Children.Add(question);rows.Children.Add(answer);rows.Children.Add(usage);rows.Children.Add(sources);
        var ask=new Button {Text="依据规则，结合本店分析",AutomationId="OpeningAiAsk"};
        var requestId=Guid.NewGuid();var fingerprint="";
        ask.Clicked+=async(_,_)=>
        {
            if(!ask.IsEnabled)return;ask.IsEnabled=false;
            try
            {
                if(shop.Direct){answer.Text="自托管店铺的 AI 授权代理尚未接入，请使用现有字段帮助；未调用模型。";return;}
                var key=$"{field}\n{question.Text}\n{current}";
                if(fingerprint!=key){requestId=Guid.NewGuid();fingerprint=key;}
                answer.Text="正在读取平台规则并核对本店上下文…";
                var response=await _aiGuidance.AskOpeningAiAsync(shop.Id,new(requestId,field,question.Text??"",current),ct);
                ct.ThrowIfCancellationRequested();
                answer.Text=$"{(response.Source=="Model"?"AI 建议":"平台规则帮助（非模型回答）")}\n{response.Advice}\n"+string.Join("\n",response.Questions.Select(q=>$"待确认：{q}"));
                usage.Text=response.Usage is {} tokens
                    ?$"{response.Provider}／{response.Model} · 输入 {tokens.InputTokens}（缓存 {tokens.CachedInputTokens}）· 输出 {tokens.OutputTokens}\n标价费用预估 ¥{response.EstimatedCost:0.000000} · 店铺扣费 ¥0.00\n{response.Notice}"
                    :response.Notice;
                sources.Children.Clear();sources.Children.Add(Text($"规则版本：{response.RulesVersion}"));
                foreach(var rule in response.Rules)sources.Children.Add(Text($"[{rule.Id}] {rule.Title}：{rule.Text}\n依据：{rule.Source}"));
            }
            catch(OperationCanceledException)when(ct.IsCancellationRequested){}
            catch(ShopOperationsRequestException error){answer.Text=error.Message;}
            catch(Exception){answer.Text="AI 指导暂不可用，可继续使用原有字段帮助；请稍后查看用量状态，不要连续重复提交。";}
            finally{ask.IsEnabled=true;}
        };
        rows.Children.Insert(4,ask);
        var month=Text("","OpeningAiMonthlyUsage");rows.Children.Add(month);
        var refresh=new Button {Text="查看本店本月 Token 与费用预览",AutomationId="OpeningAiUsage"};
        refresh.Clicked+=async(_,_)=>
        {
            refresh.IsEnabled=false;
            try
            {
                var summary=await _aiGuidance.GetOpeningAiUsageAsync(shop.Id,ct);ct.ThrowIfCancellationRequested();
                month.Text=$"{summary.Month} · 仅本店\n输入 {summary.InputTokens}（缓存 {summary.CachedInputTokens}，已含于输入）· 输出 {summary.OutputTokens}\n累计标价预估 ¥{summary.EstimatedCost:0.000000} · 待核实预算占用 ¥{summary.ReservedCost:0.000000}\n月度预算 ¥{summary.MonthlyBudget:0.00} · 店铺扣费 ¥{summary.ShopCharge:0.00}\n服务商优惠及最终账单尚未对账，预估不代表实际结算成本。\n"+
                    string.Join("\n",summary.Items.Select(i=>$"{i.CreatedAt.ToLocalTime():MM-dd HH:mm} · {i.Provider}/{i.Model} · {i.State} · 输入 {i.InputTokens?.ToString()??"待核实"}／输出 {i.OutputTokens?.ToString()??"待核实"} · 预估 {i.EstimatedCost?.ToString("0.000000")??"待对账"} 元 · {i.PriceVersion}"));
            }
            catch(OperationCanceledException)when(ct.IsCancellationRequested){}
            catch(ShopOperationsRequestException error){month.Text=error.Message;}
            catch(Exception){month.Text="用量暂不可用，尚未自动扣费。";}
            finally{refresh.IsEnabled=true;}
        };
        rows.Children.Add(refresh);
        dialog=new OpeningAiDialog(PageSurface,new ScrollView {Content=rows,Padding=18},ct);
        await Task.CompletedTask;
    }
}
