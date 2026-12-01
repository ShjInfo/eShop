using eShop.Platform.AI;

namespace eShop.ClientApp.Views;

public sealed partial class PersonalLedgerPage
{
    private CancellationTokenSource _aiLifetime;
    private Button AiEntry()
    {
        var button = new Button { Text = "✦", FontSize = 18, WidthRequest = 44, MinimumHeightRequest = 44, AutomationId = "PersonalLedgerAi",
            BackgroundColor = Color.FromArgb("#EDF4F1"), TextColor = Color.FromArgb("#176C5F"), CornerRadius = 9 };
        button.BackgroundColor = Color.FromArgb("#EDF4F1"); button.TextColor = Color.FromArgb("#176C5F");
        SemanticProperties.SetDescription(button, "AI 记账操作指导"); ToolTipProperties.SetText(button, "AI 记账操作指导");
        button.Clicked += async (_, _) => await RunAsync(ShowLedgerAiAsync); return button;
    }
    private Task ShowLedgerAiAsync()
    {
        CheckScope(); if (_aiLifetime is not null) return Task.CompletedTask;
        var scope = _scope; var lifetime = new CancellationTokenSource(); _aiLifetime = lifetime;
        string[] keys = ["manual", "import", "duplicate", "sms", "photos", "sync", "statistics", "backup", "refund", "categories", "privacy"];
        var scene = new Picker { ItemsSource = new[] { "手工记账", "导入账单", "重复核对", "银行短信", "凭据与裁剪", "多端同步", "统计与导出", "完整加密备份", "退款关联", "快捷分类", "隐私锁" }, SelectedIndex = 0, FontSize = 14 };
        var question = new Editor { Text = "手工记账应该怎样填写、核对和保存？", Placeholder = "输入记账操作问题", MaxLength = 500, AutoSize = EditorAutoSizeOption.TextChanges, MinimumHeightRequest = 65 };
        var composer = new AiQuestionComposer(question, "PersonalLedgerAiAsk");
        var answer = BusinessPageTypography.Body("选择场景后提问，AI 会依据平台已发布的小账本规则指导操作。");
        var result = new VerticalStackLayout { Spacing = 12 };
        var sources = new VerticalStackLayout { Spacing = 8 };
        var usage = new Label { Text = "提交后才调用 · 未向客户扣费", FontSize = 11, TextColor = Colors.Gray };
        OpeningAiDialog dialog = null; CancellationTokenSource active = null;
        var close = new Button { Text = "关闭", FontSize = 14, HorizontalOptions = LayoutOptions.End, MinimumHeightRequest = 44 };
        close.Clicked += (_, _) => dialog.Close();
        var rows = new VerticalStackLayout { Spacing = 12, Children =
        {
            close, BusinessPageTypography.Section("AI 记账操作指导"),
            new Label { Text = "仅发送你主动填写的问题和所选场景，不自动发送账本、短信原文、凭据图片或同步口令。请勿在问题中填写密码和验证码。", FontSize = 12, TextColor = Colors.Gray },
            scene, composer, answer, result, sources
        }};
        composer.StopRequested += (_, _) => active?.Cancel();
        var requestId = Guid.NewGuid(); string fingerprint = "";
        composer.SubmitRequested += async (_, _) =>
        {
            if (active is not null || lifetime.IsCancellationRequested) return;
            var pending = CancellationTokenSource.CreateLinkedTokenSource(lifetime.Token); active = pending; composer.IsBusy = true;
            try
            {
                CheckScope(); string selected = keys[Math.Clamp(scene.SelectedIndex, 0, keys.Length - 1)];
                string key = selected + "\n" + question.Text;
                if (key != fingerprint) { fingerprint = key; requestId = Guid.NewGuid(); }
                answer.Text = "正在读取平台规则并生成指导…"; result.Clear(); sources.Clear(); usage.Text = "正在分析…";
                var response = await _ai.AskPersonalLedgerAiAsync(new PersonalLedgerAiQuestion(requestId, selected, question.Text ?? ""), pending.Token);
                pending.Token.ThrowIfCancellationRequested();
                if (!_customers.IsCurrent(scope)) return;
                answer.Text = response.Source == "Model" ? "AI 操作建议 · 请人工核对" : "平台规则帮助 · 本次非模型回答";
                result.Add(AiGuidancePresentation.Conclusion(response.Advice, "PersonalLedgerAiConclusion"));
                AddSection("重点核对", response.Checks); AddSection("建议步骤", response.Steps); AddSection("请你确认", response.Questions);
                var details = new VerticalStackLayout { Spacing = 8, IsVisible = false };
                details.Add(BusinessPageTypography.Body($"规则版本：{response.RulesVersion}"));
                foreach (var rule in response.Rules) details.Add(BusinessPageTypography.Body($"[{rule.Id}] {rule.Title}\n{rule.Text}\n依据：{rule.Source}"));
                var toggle = new Button { Text = $"查看规则依据（{response.Rules.Length}条）", FontSize = 12, HorizontalOptions = LayoutOptions.Start };
                toggle.Clicked += (_, _) => details.IsVisible = !details.IsVisible; sources.Add(toggle); sources.Add(details);
                usage.Text = response.Usage is { } tokens ? $"本次 {tokens.InputTokens + tokens.OutputTokens:N0} Token · 预估 ¥{response.EstimatedCost:0.000000} · 未扣费"
                    : response.EstimatedCost is null ? "用量待对账 · 未扣费" : "未调用模型 · 未扣费";
                ToolTipProperties.SetText(usage, response.Notice);
            }
            catch (OperationCanceledException) { answer.Text = "已停止等待，后台已开始的分析仍可能完成并计量。"; usage.Text = "用量可能待对账 · 未扣费"; }
            catch (Services.Shops.ShopOperationsRequestException error) { answer.Text = error.Message; usage.Text = "可继续手工记账 · 未扣费"; }
            catch (InvalidOperationException error) { answer.Text = error.Message; usage.Text = "可继续手工记账 · 未扣费"; }
            catch (Exception) { answer.Text = "AI 指导暂不可用，可继续使用小账本的使用说明；请勿连续重复提交。"; usage.Text = "用量可能待对账 · 未扣费"; }
            finally { active = null; pending.Dispose(); composer.IsBusy = false; }
        };
        void AddSection(string title, string[] items)
        {
            if (items.Length == 0) return;
            result.Add(BusinessPageTypography.Section(title));
            foreach (var text in items) result.Add(BusinessPageTypography.Body("• " + text));
        }
        var panel = new Grid { Padding = 18, RowSpacing = 10, RowDefinitions = { new RowDefinition(GridLength.Star), new RowDefinition(GridLength.Auto) } };
        panel.Add(new ScrollView { Content = rows }); panel.Add(usage, 0, 1);
        dialog = new OpeningAiDialog(_surface, panel, lifetime.Token, () => { _aiLifetime = null; lifetime.Cancel(); lifetime.Dispose(); });
        return Task.CompletedTask;
    }
}
