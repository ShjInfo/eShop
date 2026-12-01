using eShop.ClientApp.Services.Identity;
using eShop.ClientApp.Services.Shops;
using eShop.Platform.AI;

namespace eShop.ClientApp.Views;

public sealed class LedgerRecognitionRulesPage : ContentPageBase
{
    private readonly ShopRegistrationService _service;
    private readonly CustomerContext _customers;
    private readonly CustomerContext.Scope _scope;
    private readonly VerticalStackLayout _rows = new() { Spacing = 14 };
    private readonly Label _notice = BusinessPageTypography.Body("");
    private readonly Picker _status = new() { ItemsSource = new[] { "Pending", "Published", "Rejected", "Withdrawn" }, SelectedIndex = 0, FontSize = 14 };
    private LedgerRuleCandidate[] _rules = [];
    private bool _working;
    public LedgerRecognitionRulesPage(ShopRegistrationService service, CustomerContext customers)
    {
        _service = service; _customers = customers; _scope = customers.Current.Scope; Title = "账单识别规则";
        _status.SelectedIndexChanged += (_, _) => Render();
        var refresh = new Button { Text = "刷新规则", FontSize = 14, MinimumHeightRequest = 44 };
        refresh.Clicked += async (_, _) => await LoadAsync();
        Content = new ScrollView { Content = new VerticalStackLayout { Padding = 16, Spacing = 12, Children =
        {
            BusinessPageTypography.Body("改进的是账单识别规则，不是训练模型参数。这里只展示客户自愿贡献的公共字段映射和短信金额定位模板。确认次数不代表正确性，请独立核对后发布；可随时停用。"),
            new Label { Text = "Pending 待审核 · Published 已发布 · Rejected 已驳回 · Withdrawn 已停用", FontSize = 12, TextColor = Colors.Gray }, _status, refresh, _notice, _rows
        } } };
        TaskPageNavigation.Attach(this, fallback: "//Main/PlatformMaintenance", fullscreen: false);
        AdminNavigationHost.WrapChild(this, "ledger-recognition-rules");
    }
    protected override async void OnAppearing() { base.OnAppearing(); await LoadAsync(); }
    private void CheckScope()
    { if (!_customers.IsCurrent(_scope)) { _rules = []; _rows.Clear(); throw new InvalidOperationException("账号或环境已切换，请重新打开规则管理。"); } }
    private async Task LoadAsync()
    {
        if (_working) return; _working = true;
        try
        {
            CheckScope(); using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
            var rules = await _service.LedgerRecognitionRulesAsync(timeout.Token); CheckScope(); _rules = rules; Render(); _notice.Text = $"共 {rules.Length} 条候选与已审核规则。";
        }
        catch (Exception ex) { _rules = []; _rows.Clear(); _notice.Text = ex is InvalidOperationException ? ex.Message : "规则读取失败，请核对平台管理员权限和连接。"; }
        finally { _working = false; }
    }
    private void Render()
    {
        _rows.Clear();
        if (!_customers.IsCurrent(_scope)) return;
        foreach (var row in _rules.Where(x => x.Status == _status.SelectedItem?.ToString()))
        {
            var body = new VerticalStackLayout { Spacing = 8 };
            body.Add(BusinessPageTypography.Section($"{row.Source} · {row.Confirmations} 人确认 · {row.Status}"));
            body.Add(BusinessPageTypography.Body(row.Rule.Kind == "columns" ? string.Join("\n", row.Rule.Columns.Select(x => $"{x.Key} → 第 {x.Value + 1} 列 {row.Headers[x.Value]}"))
                : $"金额前缀：{row.Rule.AmountPrefix}\n金额后缀：{row.Rule.AmountSuffix}\n方向：{row.Rule.Direction} · {row.Rule.Currency}"));
            body.Add(new Label { Text = $"版本：{row.Version}\n更新：{row.UpdatedAt.ToLocalTime():yyyy-MM-dd HH:mm}", FontSize = 12, TextColor = Colors.Gray });
            var reason = new Entry { Placeholder = "审核依据（不要填写客户资料）", MaxLength = 200, FontSize = 14 }; body.Add(reason);
            var actions = new HorizontalStackLayout { Spacing = 8 };
            foreach (var decision in row.Status == "Published" ? new[] { ("Withdraw", "停用") } : new[] { ("Publish", "审核发布"), ("Reject", "驳回") })
            {
                var button = new Button { Text = decision.Item2, FontSize = 14, MinimumHeightRequest = 44 };
                button.Clicked += async (_, _) =>
                {
                    if (_working) return; _working = true; actions.IsEnabled = false;
                    try
                    {
                        CheckScope(); using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
                        await _service.ReviewLedgerRuleAsync(row.Id, new(decision.Item1, reason.Text ?? ""), timeout.Token); CheckScope();
                        _notice.Text = "审核决定已保存。";
                    }
                    catch (Exception ex) { _notice.Text = ex is InvalidOperationException ? ex.Message : "审核未完成，请检查权限和审核说明。"; }
                    finally { _working = false; actions.IsEnabled = true; }
                    await LoadAsync();
                };
                actions.Add(button);
            }
            body.Add(actions); _rows.Add(new Border { Padding = 12, Content = body, Stroke = Color.FromArgb("#DCE8E2") });
        }
    }
}
