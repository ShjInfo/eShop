using eShop.Platform.AI;
using eShop.PlatformBilling;

namespace eShop.ClientApp.Views;

public partial class PlatformExpensesView
{
    private OpeningAiDialog _headquartersAi;

    private void ShowHeadquartersVoucherAi(DatePicker postingDate, PlatformJournalAccount[] accounts, CancellationToken pageLifetime,
        Func<bool> editorIsCurrent, Func<VoucherEntryAiSuggestion, string> apply)
    {
        if (_headquartersAi is not null || !IsCurrent(pageLifetime) || !editorIsCurrent()) return;
        var lifetime = CancellationTokenSource.CreateLinkedTokenSource(pageLifetime);
        var question = new Editor { Placeholder = "描述一笔实际业务", MaxLength = 500, MinimumHeightRequest = 84, FontSize = 14 };
        var composer = new AiQuestionComposer(question, "HeadquartersVoucherAiAsk");
        var status = BusinessPageTypography.Body("");
        var result = new VerticalStackLayout { Spacing = 8 };
        var usage = new Label { FontSize = 11, Text = "尚未请求指导", TextColor = Colors.Gray, MaxLines = 1 };
        var confirm = Action("采用并填入凭证");
        confirm.AutomationId = "HeadquartersVoucherAiApply";
        confirm.IsVisible = false;
        var close = Action("×");
        close.AutomationId = "HeadquartersVoucherAiClose";
        SemanticProperties.SetDescription(close, "关闭指导");
        close.Clicked += (_, _) => _headquartersAi?.Close();
        var header = new Grid { ColumnDefinitions = [new(GridLength.Star), new(GridLength.Auto)] };
        header.Add(BusinessPageTypography.Title("AI 凭证录入建议"));
        header.Add(close, 1);
        var content = new VerticalStackLayout { Spacing = 8, Children =
        {
            BusinessPageTypography.Body("只写业务性质、金额和实际收付。请省略姓名、账号和原单编号。附件不会发送。"),
            composer, status, result
        }};
        var panel = new Grid { Padding = 16, RowSpacing = 8,
            RowDefinitions = [new(GridLength.Auto), new(GridLength.Star), new(GridLength.Auto), new(GridLength.Auto)] };
        panel.Add(header);
        panel.Add(new ScrollView { Content = content }, 0, 1);
        panel.Add(confirm, 0, 2);
        panel.Add(usage, 0, 3);

        CancellationTokenSource active = null;
        VoucherEntryAiSuggestion suggestion = null;
        (DateOnly Day, string Text) current = default, answered = default;
        var requestId = Guid.Empty;
        bool IsEditorCurrent() => !lifetime.IsCancellationRequested && IsCurrent(pageLifetime) && editorIsCurrent();
        (DateOnly Day, string Text) Input() =>
            (postingDate.Date is { } date ? DateOnly.FromDateTime(date) : default, question.Text?.Trim() ?? "");

        composer.StopRequested += (_, _) => active?.Cancel();
        question.TextChanged += (_, _) => confirm.IsEnabled = suggestion is not null && Input() == answered;
        confirm.Clicked += (_, _) =>
        {
            if (!IsEditorCurrent() || suggestion is null || Input() != answered)
            { status.Text = "业务事实或凭证日期已变化，请重新生成建议。"; return; }
            if (apply(suggestion) is { } error) { status.Text = error; return; }
            _headquartersAi?.Close();
        };
        composer.SubmitRequested += async (_, _) =>
        {
            if (active is not null || !IsEditorCurrent()) return;
            var asked = Input();
            if (asked.Day == default || string.IsNullOrWhiteSpace(asked.Text))
            { status.Text = "请核对凭证日期并说明实际业务。"; return; }
            if (asked != current) { current = asked; requestId = Guid.NewGuid(); }
            using var pending = CancellationTokenSource.CreateLinkedTokenSource(lifetime.Token);
            active = pending;
            composer.IsBusy = true;
            suggestion = null;
            confirm.IsVisible = false;
            result.Clear();
            status.Text = "正在依据平台规则生成建议…";
            try
            {
                var answer = await _service.AskHeadquartersVoucherAiAsync(new(requestId, asked.Day, asked.Text), pending.Token);
                if (!IsEditorCurrent() || pending.IsCancellationRequested) return;
                if (Input() != asked) { status.Text = "业务事实或凭证日期已变化，请重新生成建议。"; return; }
                status.Text = "";
                result.Add(AiGuidancePresentation.Conclusion(answer.Advice, "HeadquartersVoucherAiConclusion"));
                AddSection("重点核对", answer.Checks);
                AddSection("请你确认", answer.Questions);
                if (answer.SuggestedEntry is { } entry)
                {
                    AddSection("待核对分录", entry.Lines.Select(line =>
                        $"{line.AccountCode} {accounts.FirstOrDefault(account => account.Code == line.AccountCode)?.Name} · " +
                        (line.Debit > 0 ? $"借 {line.Debit:N2} 元" : $"贷 {line.Credit:N2} 元")));
                    suggestion = entry;
                    answered = asked;
                    confirm.IsEnabled = true;
                    confirm.IsVisible = true;
                }
                AddSection("建议步骤", answer.Steps);
                var rules = new VerticalStackLayout { Spacing = 6, IsVisible = false };
                foreach (var rule in answer.Rules) rules.Add(BusinessPageTypography.Body($"{rule.Title}\n{rule.Text}\n依据：{rule.Source}"));
                var toggle = Action($"规则依据 · {answer.RulesVersion}");
                toggle.Clicked += (_, _) => rules.IsVisible = !rules.IsVisible;
                result.Add(toggle);
                result.Add(rules);
                usage.Text = answer.Usage is { } count
                    ? $"总部用量 {count.InputTokens + count.OutputTokens:N0} Token · 预估 ¥{answer.EstimatedCost:0.000000}"
                    : answer.EstimatedCost is null ? "总部用量待对账" : "未调用模型";
                ToolTipProperties.SetText(usage, answer.Notice);
            }
            catch (OperationCanceledException) when (pending.IsCancellationRequested)
            { if (IsEditorCurrent()) status.Text = "已停止等待，后台已开始的分析仍可能完成并计量。"; }
            catch (eShop.ClientApp.Services.Shops.ShopOperationsRequestException error)
            { if (IsEditorCurrent()) status.Text = error.Message; }
            catch (Exception)
            { if (IsEditorCurrent()) status.Text = "AI 指导暂不可用，可以继续手工填制凭证。"; }
            finally { active = null; composer.IsBusy = false; }
        };
        _headquartersAi = new OpeningAiDialog(_financeSurface, panel, pageLifetime, () =>
        {
            _headquartersAi = null;
            lifetime.Cancel();
            lifetime.Dispose();
        });

        void AddSection(string title, IEnumerable<string> lines)
        {
            var items = lines.ToArray();
            if (items.Length == 0) return;
            result.Add(BusinessPageTypography.Section(title));
            foreach (var item in items) result.Add(BusinessPageTypography.Body(item));
        }
    }
}
