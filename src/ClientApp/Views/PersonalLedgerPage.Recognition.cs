using eShop.ClientApp.Services.PersonalLedger;
using eShop.Platform.AI;

namespace eShop.ClientApp.Views;

public sealed partial class PersonalLedgerPage
{
    private static View Field(string label, View field) => new VerticalStackLayout { Spacing = 4, Children = { BusinessPageTypography.Body(label), field } };
    private async Task ReviewRecognizedSmsAsync(string original, LedgerRecognitionRule rule, Guid requestId)
    {
        CheckScope(); var scope = _scope;
        var draft = LedgerSmsParser.Parse(original, DateTime.Now, rule);
        var editable = rule.Direction == "退款" ? draft.Entry with { Direction = "退款" } : draft.Entry;
        var snapshot = await _store.SnapshotAsync(Owner); CheckScope();
        if (snapshot.Records.Any(x => x.Id == draft.Entry.Id || x.Id == LedgerSmsParser.LegacyId(original, draft.Entry.OccurredAt))) throw new FormatException("这条短信已记入或曾被删除，本次不会重复记账。");
        var page = new ContentPage { Title = "核对短信识别" };
        bool duplicate = snapshot.Records.Any(x => x.Entry is not null && LedgerEntry.PossibleDuplicate(x.Entry, draft.Entry));
        var contribute = new CheckBox { IsChecked = false, IsEnabled = LedgerRecognitionValidation.CanContribute(rule, []) };
        var body = new VerticalStackLayout { Padding = 16, Spacing = 12, Children =
        {
            BusinessPageTypography.Body(string.Join("\n", draft.Warnings)), BusinessPageTypography.Body(editable.Display),
            BusinessPageTypography.Body(duplicate ? "发现同日同金额的疑似重复流水，请核对其他来源是否已记账。" : "请核对原始交易和收支方向，下一步仍需主动保存。"),
            new HorizontalStackLayout { Spacing = 8, Children = { contribute, new Label { Text = "自愿贡献公共金额定位模板供审核，不贡献短信原文", FontSize = 14, VerticalOptions = LayoutOptions.Center } } }
        } };
        var next = RecognitionButton(duplicate ? "仍需新增，继续核对" : "继续填写");
        next.Clicked += async (_, _) =>
        {
            next.IsEnabled = false;
            try
            {
                CheckScope(); bool share = contribute.IsChecked;
                await EditAsync(editable, true, share ? entry => entry.Amount != draft.Entry.Amount || entry.Currency != draft.Entry.Currency
                    ? Task.FromResult("金额或币种已修改，本次不贡献原定位模板。")
                    : ContributeRuleAsync(requestId, "银行短信", [], rule with { Direction = entry.Direction }) : null);
            }
            finally { next.IsEnabled = true; }
        };
        body.Add(next); page.Content = new ScrollView { Content = body }; GuardPage(page, scope); await Navigation.PushAsync(page);
    }
    private async Task ImportOptionsAsync(List<string[]> rows)
    {
        CheckScope(); var scope = _scope;
        if (rows.Count == 0) throw new FormatException("账单没有可读内容。");
        var page = new ContentPage { Title = "导入账单" };
        var source = new Picker { ItemsSource = new[] { "微信", "支付宝", "银行" }, SelectedIndex = rows.Any(x => x.Contains("交易订单号")) ? 1 : 0, FontSize = 14 };
        int[] choices = Enumerable.Range(0, Math.Min(rows.Count, 50)).Where(i => rows[i].Length > 1).ToArray();
        if (choices.Length == 0) throw new FormatException("没有找到多列表头，请检查文件格式。");
        var header = new Picker { FontSize = 14, ItemsSource = choices.Select(i => $"第 {i + 1} 行 · " + string.Join(" / ", rows[i].Take(5))).ToArray() };
        int best = choices.OrderByDescending(i => rows[i].Count(x => LedgerRecognitionValidation.SafeHeaders.Contains(x.Trim(), StringComparer.OrdinalIgnoreCase))).First();
        header.SelectedIndex = Array.IndexOf(choices, best);
        var ai = new Switch { IsToggled = false, AutomationId = "LedgerImportAiSwitch" };
        var error = BusinessPageTypography.Body("");
        var next = RecognitionButton("识别并预览");
        next.Clicked += async (_, _) =>
        {
            next.IsEnabled = false;
            try
            {
                CheckScope();
                if (!ai.IsToggled) await PreviewAsync(LedgerImporter.Parse(rows));
                else
                {
                    int selected = choices[header.SelectedIndex];
                    string[] names = rows[selected].Select(x => LedgerRecognitionValidation.Redact(x.Trim())).ToArray();
                    await RecognitionConsentAsync("columns", source.SelectedItem.ToString(), names, "", response =>
                        MapColumnsAsync(rows, selected, source.SelectedItem.ToString(), response.Rule, response.RequestId));
                }
            }
            catch (Exception ex) { error.Text = ex is FormatException or InvalidOperationException ? ex.Message : "导入未完成，请检查文件或选择手工映射。"; }
            finally { next.IsEnabled = true; }
        };
        page.Content = new ScrollView { Content = new VerticalStackLayout { Padding = 16, Spacing = 12, Children =
        {
            BusinessPageTypography.Body("关闭AI时，微信和支付宝标准账单在本机识别。银行或其他列布局可手工映射。文件明细和金额始终在本机解析。"),
            Field("来源", source), Field("表头行（AI／手工映射使用）", header), Field("AI辅助识别 · 默认关闭", ai), next,
            Action("手工映射字段", () => MapColumnsAsync(rows, choices[header.SelectedIndex], source.SelectedItem.ToString(), null, null)), error
        } } };
        GuardPage(page, scope); await Navigation.PushAsync(page);
    }

    private async Task RecognitionConsentAsync(string kind, string source, string[] headers, string text, Func<LedgerRecognitionAnswer, Task> accepted)
    {
        CheckScope(); var scope = _scope;
        var page = new ContentPage { Title = "确认AI发送内容" };
        var preview = new Editor { Text = kind == "columns" ? string.Join("\n", headers.Select((x, i) => $"{i + 1}. {x}")) : text,
            IsReadOnly = true, AutoSize = EditorAutoSizeOption.TextChanges, FontSize = 14, MinimumHeightRequest = 120 };
        var notice = BusinessPageTypography.Body("正在读取模型服务信息；此时未发送账单或短信内容。");
        var consent = new CheckBox { IsChecked = false };
        var send = RecognitionButton("同意发送本次内容并识别"); send.IsEnabled = false;
        var error = BusinessPageTypography.Body("");
        Guid requestId = Guid.NewGuid(); bool working = false;
        bool visible = true; CancellationTokenSource pending = null;
        page.Appearing += (_, _) => visible = true;
        page.Disappearing += (_, _) => { visible = false; pending?.Cancel(); };
        send.Clicked += async (_, _) =>
        {
            if (working || !consent.IsChecked) { error.Text = "请先勾选本次发送授权。"; return; }
            working = true; send.IsEnabled = false;
            try
            {
                CheckScope(); using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(80)); pending = timeout;
                var response = await _ai.RecognizeLedgerAsync(new(requestId, kind, source, headers, text, true), timeout.Token);
                if (!visible || Navigation.NavigationStack.LastOrDefault() != page) return;
                CheckScope(); error.Text = response.Notice;
                if (response.Rule is not null) await accepted(response);
            }
            catch (OperationCanceledException) { error.Text = "已停止等待。后台已开始的分析仍可能完成并计量，不会自动重复调用。"; }
            catch (Exception ex) { error.Text = ex is InvalidOperationException or FormatException ? ex.Message : "AI识别暂不可用，请返回选择本机识别或手工记账；本次不会自动重试。"; }
            finally { pending = null; working = false; send.IsEnabled = true; }
        };
        page.Content = new ScrollView { Content = new VerticalStackLayout { Padding = 16, Spacing = 12, Children =
        {
            notice, BusinessPageTypography.Section(kind == "columns" ? "仅发送以下列标题，不发送数据行" : "仅发送以下脱敏短信，请核对"), preview,
            new HorizontalStackLayout { Spacing = 8, Children = { consent, new Label { Text = "我同意本次发送给平台配置的模型服务", FontSize = 14, VerticalOptions = LayoutOptions.Center } } },
            new Label { Text = "使用AI不代表同意贡献规则；未授权时可返回继续本机操作。请勿发送密码、验证码或不愿分享的内容。", FontSize = 12, TextColor = Colors.Gray }, send, error
        } } };
        GuardPage(page, scope); await Navigation.PushAsync(page);
        try
        {
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(15));
            var info = await _ai.LedgerRecognitionPrivacyAsync(timeout.Token); CheckScope(); if (!visible) return;
            notice.Text = $"服务商：{info.Provider} · 模型：{info.Model}\n{info.Notice}"; send.IsEnabled = true;
        }
        catch { notice.Text = "无法取得模型服务说明，请返回使用本机识别或手工记账。"; }
    }

    private async Task MapColumnsAsync(List<string[]> rows, int headerIndex, string source, LedgerRecognitionRule suggested, Guid? requestId)
    {
        CheckScope(); var scope = _scope;
        var page = new ContentPage { Title = "核对字段映射" };
        var body = new VerticalStackLayout { Padding = 16, Spacing = 12 };
        body.Add(BusinessPageTypography.Body("请对照原文件核对列位置。AI只提供建议，金额和日期在本机解析。退款行须手工关联原支出，不能直接导入。"));
        string[] labels = ["日期", "交易金额", "借方／支出金额", "贷方／收入金额", "收支方向", "币种", "交易对方", "备注", "交易单号", "交易状态"];
        string[] options = ["不使用", .. rows[headerIndex].Select((x, i) => $"{i + 1}. {x}")];
        var pickers = new Dictionary<string, Picker>();
        for (int i = 0; i < LedgerRecognitionValidation.Fields.Length; i++)
        {
            string field = LedgerRecognitionValidation.Fields[i];
            int selected = suggested?.Columns.GetValueOrDefault(field, -1) ?? -1;
            var picker = new Picker { ItemsSource = options, SelectedIndex = selected + 1, FontSize = 14 };
            pickers.Add(field, picker); body.Add(Field(labels[i], picker));
        }
        // Missing direction must be explicitly selected by the customer.
        var direction = new Picker { ItemsSource = new[] { "支出", "收入", "不计收支" }, SelectedIndex = -1, FontSize = 14 };
        var currency = new Entry { Text = suggested?.Currency ?? "CNY", MaxLength = 3, FontSize = 14 };
        var contribute = new CheckBox { IsChecked = false, IsEnabled = requestId.HasValue };
        body.Add(Field("无方向列时的统一方向（请主动选择）", direction)); body.Add(Field("无币种列时的币种", currency));
        body.Add(new HorizontalStackLayout { Spacing = 8, Children = { contribute, new Label { Text = "自愿贡献已核对的公共列名和映射，供审核改进规则", FontSize = 14, VerticalOptions = LayoutOptions.Center } } });
        body.Add(new Label { Text = "不贡献数据行、金额或交易对方。只有成功保存流水后才提交；包含自定义或个人资料的列名不收集。", FontSize = 12, TextColor = Colors.Gray });
        var error = BusinessPageTypography.Body("");
        var next = RecognitionButton("解析并逐笔核对");
        next.Clicked += async (_, _) =>
        {
            next.IsEnabled = false;
            try
            {
                CheckScope(); var columns = pickers.Where(x => x.Value.SelectedIndex > 0).ToDictionary(x => x.Key, x => x.Value.SelectedIndex - 1);
                if (!columns.ContainsKey("direction") && !(columns.ContainsKey("debit") && columns.ContainsKey("credit")) && direction.SelectedIndex < 0) throw new FormatException("请选择没有方向列时的收支方向。");
                var rule = new LedgerRecognitionRule("columns", columns, Direction: direction.SelectedItem?.ToString() ?? "支出", Currency: currency.Text?.Trim().ToUpperInvariant() ?? "");
                var result = LedgerMappedImporter.Parse(rows, headerIndex, source, rule);
                bool share = contribute.IsChecked;
                if (share && !LedgerRecognitionValidation.CanContribute(rule, rows[headerIndex])) throw new FormatException("此表头含非公共字段，请取消贡献后继续；原始账单不会收集。");
                var sharedHeaders = rows[headerIndex].Select(x => LedgerRecognitionValidation.Redact(x.Trim())).ToArray();
                await PreviewAsync(result, requireReview: true, afterSaved: share && requestId.HasValue ? () => ContributeRuleAsync(requestId.Value, source, sharedHeaders, rule) : null);
            }
            catch (Exception ex) { error.Text = ex is FormatException or InvalidOperationException ? ex.Message : "解析未完成，请核对映射。"; }
            finally { next.IsEnabled = true; }
        };
        body.Add(next); body.Add(error); page.Content = new ScrollView { Content = body }; GuardPage(page, scope); await Navigation.PushAsync(page);
    }
    private async Task<string> ContributeRuleAsync(Guid requestId, string source, string[] headers, LedgerRecognitionRule rule)
    {
        try
        {
            CheckScope(); using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(20));
            var response = await _ai.ContributeLedgerRuleAsync(new(requestId, Guid.NewGuid(), source, headers, rule, true), timeout.Token);
            CheckScope(); return response.Notice;
        }
        catch { return "流水已保存在本机；规则贡献未完成，不影响记账。"; }
    }
    private static Button RecognitionButton(string text) => new() { Text = text, FontSize = 14, MinimumHeightRequest = 44,
        BackgroundColor = Color.FromArgb("#176C5F"), TextColor = Colors.White, CornerRadius = 9 };
}
