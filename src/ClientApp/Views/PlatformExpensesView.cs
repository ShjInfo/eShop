using System.Globalization;
using System.Text.Json;
using eShop.ClientApp.Services.Identity;
using eShop.ClientApp.Services.Shops;
using eShop.PlatformBilling;

namespace eShop.ClientApp.Views;

public sealed class PlatformExpensesView : ContentPageBase, IQueryAttributable
{
    private static readonly DateTime EarliestPayment = new(2000, 1, 1);
    private readonly ShopRegistrationService _service;
    private readonly CustomerContext _customers;
    private readonly VerticalStackLayout _results = new() { Spacing = 12 };
    private readonly Label _monthLabel = BusinessPageTypography.Section("");
    private readonly Label _status = BusinessPageTypography.Body("");
    private readonly Button _previous = Action("上月");
    private readonly Button _next = Action("下月");
    private readonly Button _refresh = Action("刷新");
    private readonly AdminNavigationHost _host;
    private CancellationTokenSource _lifetime;
    private CustomerContext.Scope _account;
    private DateTime _month = CurrentMonth();
    private bool _community;
    private bool _busy;

    public PlatformExpensesView(ShopRegistrationService service, CustomerContext customers)
    {
        _service = service;
        _customers = customers;
        Title = "平台财务";
        var controls = new FlexLayout
        {
            Wrap = Microsoft.Maui.Layouts.FlexWrap.Wrap,
            AlignItems = Microsoft.Maui.Layouts.FlexAlignItems.Center
        };
        foreach (var item in new View[] { _monthLabel, _previous, _next, _refresh })
        {
            item.Margin = new Thickness(0, 0, 8, 4);
            controls.Add(item);
        }
        Content = new ScrollView
        {
            Content = new VerticalStackLayout { Padding = 16, Spacing = 12, Children = { controls, _status, _results } }
        };
        AdminNavigationHost.WrapChild(this, "platform-expenses", true);
        _host = (AdminNavigationHost)Content;
        _previous.Clicked += async (_, _) => await MoveAsync(-1);
        _next.Clicked += async (_, _) => await MoveAsync(1);
        _refresh.Clicked += async (_, _) => await MoveAsync(0);
    }

    public void ApplyQueryAttributes(IDictionary<string, object> query)
    {
        _community = query.TryGetValue("scope", out var value) && value?.ToString() == "community";
        Title = _community ? "小区财务" : "平台财务";
        _host.UpdateCurrentSection(_community ? "community-expenses" : "platform-expenses");
    }

    protected override async void OnAppearing()
    {
        base.OnAppearing();
        _lifetime = new CancellationTokenSource();
        _account = _customers.Current.Scope;
        _customers.Changed += AccountChanged;
        _status.Text = "";
        _host.SetPageHeader(Title, _community ? "责任中心" : "总部支出凭证");
        await MoveAsync(0);
    }

    protected override void OnDisappearing()
    {
        _customers.Changed -= AccountChanged;
        _lifetime?.Cancel();
        _lifetime?.Dispose();
        _lifetime = null;
        _busy = false;
        _results.Clear();
        base.OnDisappearing();
    }

    private void AccountChanged()
    {
        if (_customers.IsCurrent(_account)) return;
        _lifetime?.Cancel();
        Dispatcher.Dispatch(() =>
        {
            if (_customers.IsCurrent(_account)) return;
            _results.Clear();
            _status.Text = "账号已切换，请重新打开财务页面。";
            _host.ClearAccess();
            UpdateControls();
        });
    }

    private bool IsCurrent(CancellationToken ct) => _lifetime is not null && _lifetime.Token == ct &&
        !ct.IsCancellationRequested && _customers.IsCurrent(_account);

    private static DateTime Today() => DateTimeOffset.UtcNow.ToOffset(TimeSpan.FromHours(8)).Date;
    private static DateTime CurrentMonth()
    {
        var date = Today();
        return new(date.Year, date.Month, 1);
    }
    private static string Money(decimal amount) => amount.ToString("N2", CultureInfo.InvariantCulture);

    private async Task MoveAsync(int offset)
    {
        if (_busy || _lifetime is null || !IsCurrent(_lifetime.Token)) return;
        var target = _month.AddMonths(offset);
        if (target < EarliestPayment || target > CurrentMonth()) return;
        _month = target;
        _results.Clear();
        await RunAsync(LoadAsync, "正在读取财务凭证…");
    }

    private async Task LoadAsync(CancellationToken ct)
    {
        var month = _month.ToString("yyyy-MM", CultureInfo.InvariantCulture);
        _monthLabel.Text = month;
        if (Shell.Current is AppShell shell)
            await shell.RefreshMaintenanceAccessAsync(force: true);
        if (!IsCurrent(ct)) return;
        if (Shell.Current is not AppShell active || !(_community ? active.CanMaintain : active.IsPlatformAdmin))
        {
            _results.Clear();
            _status.Text = "当前账号没有该财务权限。";
            return;
        }
        if (_community)
        {
            var report = await _service.ReadDistrictExpensesAsync(month, ct);
            if (!IsCurrent(ct)) return;
            _results.Clear();
            RenderDistricts(report);
            return;
        }
        var header = await _service.ReadPlatformExpenseAccountsAsync(ct);
        var book = await _service.ReadHeadquartersExpensesAsync(month, ct);
        if (!IsCurrent(ct)) return;
        _results.Clear();
        RenderHeadquarters(header, book);
    }

    private void RenderHeadquarters(PlatformFeeAccountingHeader header, PlatformExpenseBook book)
    {
        _results.Add(BusinessPageTypography.Section("总部支出凭证"));
        _results.Add(BusinessPageTypography.Body($"总部当月已付支出 {Money(book.Total)} 元"));
        if (header.LegalName is null)
        {
            _results.Add(BusinessPageTypography.Body("请先按实际签约资料确认总部签约公司。"));
            _results.Add(AccountForm("确认签约主体", "实际签约公司全称", 160,
                (value, ct) => _service.RegisterHeadquartersExpenseAccountAsync(new(value, null), ct)));
        }
        else
        {
            if (header.BankAccounts.Length > 0) _results.Add(ExpenseForm("hq", "总部", header.BankAccounts));
            else _results.Add(BusinessPageTypography.Body("请先登记总部实际付款账户。"));
            _results.Add(AccountForm("登记总部银行账户", "开户行简称和账户尾号", 80,
                (value, ct) => _service.RegisterHeadquartersExpenseAccountAsync(new(header.LegalName, value), ct)));
        }
        AddExpenseRows(book.RecentExpenses);
    }

    private void RenderDistricts(PlatformResponsibilityReport report)
    {
        if (report.Control is { } control)
        {
            _results.Add(BusinessPageTypography.Section(report.Balanced == true
                ? "小区、总部及未归属合计与总账一致" : "责任中心合计有差异，请核对凭证"));
            _results.Add(BusinessPageTypography.Body($"当月已付支出 {Money(control.Expense)} 元，借方 {Money(control.Debit)} 元，贷方 {Money(control.Credit)} 元"));
        }
        foreach (var row in report.Centers)
        {
            _results.Add(BusinessPageTypography.Section(row.Active ? row.Name : $"{row.Name}（已停用）"));
            _results.Add(BusinessPageTypography.Body($"应收 {Money(row.Receivable)} 元 · 实收 {Money(row.Received)} 元 · 未收 {Money(row.Outstanding)} 元"));
            _results.Add(BusinessPageTypography.Body($"收入 {Money(row.Income)} 元 · 实际到账 {Money(row.CashIn)} 元 · 已付支出 {Money(row.Expense)} 元"));

            var scope = report.DistrictExpenseScopes.FirstOrDefault(s => s.DistrictId.ToString("D") == row.Key);
            if (scope is null) continue;
            if (scope.BankAccounts.Length > 0) _results.Add(ExpenseForm(row.Key, row.Name, scope.BankAccounts));
            else _results.Add(BusinessPageTypography.Body("请先登记本区实际付款账户。"));
            _results.Add(AccountForm("登记本区付款账户", "开户行简称和账户尾号", 80,
                (value, ct) => _service.RegisterDistrictExpenseAccountAsync(scope.DistrictId, new(value), ct)));
        }
        AddExpenseRows(report.RecentExpenses);
    }

    private void AddExpenseRows(PlatformExpenseRow[] rows)
    {
        _results.Add(BusinessPageTypography.Section("已付支出凭证"));
        if (rows.Length == 0) _results.Add(BusinessPageTypography.Body("所选月份暂无已付支出凭证。"));
        foreach (var row in rows)
        {
            _results.Add(new VerticalStackLayout
            {
                Spacing = 2,
                Children =
                {
                    BusinessPageTypography.Section($"PFE-{row.Id} · {row.CenterName} · {Money(row.Amount)} 元"),
                    BusinessPageTypography.Body($"{row.PostingDate:yyyy-MM-dd} · {row.Description}"),
                    new Label { Text = $"{row.BankLabel} · 流水 {row.Reference}", FontSize = BusinessPageTypography.CaptionSize }
                }
            });
        }
    }

    private View AccountForm(string title, string placeholder, int maxLength, Func<string, CancellationToken, Task> save)
    {
        var entry = new Entry { Placeholder = placeholder, MaxLength = maxLength, FontSize = BusinessPageTypography.BodySize };
        var button = Action("确认保存");
        button.Clicked += async (_, _) =>
        {
            var value = entry.Text?.Trim();
            if (string.IsNullOrEmpty(value)) { _status.Text = $"请填写{placeholder}。"; return; }
            await ConfirmAsync(title, value, ct => save(value, ct));
        };
        return Disclosure(title, entry, button);
    }

    private View ExpenseForm(string centerKey, string centerName, PlatformFeeBankAccount[] banks)
    {
        var bank = new Picker { Title = "选择实际付款银行账户", FontSize = BusinessPageTypography.BodySize,
            ItemsSource = banks.Select(x => x.Label).ToArray() };
        var date = new DatePicker { Date = Today(), MinimumDate = EarliestPayment, MaximumDate = Today(), FontSize = BusinessPageTypography.BodySize };
        var reference = new Entry { Placeholder = "银行付款流水编号", MaxLength = 200, FontSize = BusinessPageTypography.BodySize };
        var description = new Entry { Placeholder = "支出用途", MaxLength = 300, FontSize = BusinessPageTypography.BodySize };
        var amount = new Entry { Placeholder = "已付金额（元）", Keyboard = Keyboard.Numeric, FontSize = BusinessPageTypography.BodySize };
        var button = Action("核对并登记");
        button.Clicked += async (_, _) =>
        {
            var paymentDate = date.Date ?? Today();
            var receipt = reference.Text?.Trim();
            var use = description.Text?.Trim();
            const NumberStyles style = NumberStyles.AllowDecimalPoint;
            var rawAmount = amount.Text?.Trim();
            if (bank.SelectedIndex < 0 || string.IsNullOrEmpty(receipt) || string.IsNullOrEmpty(use) ||
                !(decimal.TryParse(rawAmount, style, CultureInfo.CurrentCulture, out var paid) ||
                  decimal.TryParse(rawAmount, style, CultureInfo.InvariantCulture, out paid)) ||
                paid <= 0 || paid >= 100000000000000000000m || decimal.Round(paid, 2) != paid)
            {
                _status.Text = "请选择付款账户，填写流水、用途和两位小数以内的正金额。";
                return;
            }
            var selected = banks[bank.SelectedIndex];
            var input = new PlatformExpenseInput(centerKey, DateOnly.FromDateTime(paymentDate), selected.Id, receipt, use, paid);
            await ConfirmAsync("核对实际付款",
                $"{centerName} · {paymentDate:yyyy-MM-dd}\n{selected.Label} · {receipt}\n{use} · {Money(paid)} 元",
                ct => _service.RecordPlatformExpenseAsync(input, ct), paymentDate);
        };
        return Disclosure("登记已付支出", bank, BusinessPageTypography.Body("实际付款日期"), date, reference, description, amount, button);
    }

    private async Task ConfirmAsync(string title, string detail, Func<CancellationToken, Task> write, DateTime? paymentDate = null)
    {
        if (_busy || _lifetime is null || !IsCurrent(_lifetime.Token)) return;
        await RunAsync(async ct =>
        {
            if (!await DisplayAlertAsync(title, detail, "确认", "返回核对") || !IsCurrent(ct)) return;
            await write(ct);
            if (!IsCurrent(ct)) return;
            if (paymentDate is { } date) _month = new DateTime(date.Year, date.Month, 1);
            _status.Text = paymentDate.HasValue ? "支出凭证已登记。" : "已保存。";
            _results.Clear();
            await LoadAsync(ct);
        }, "");
    }

    private async Task RunAsync(Func<CancellationToken, Task> run, string status)
    {
        var ct = _lifetime.Token;
        _busy = true;
        _status.Text = status;
        UpdateControls();
        try
        {
            await run(ct);
            if (IsCurrent(ct) && _status.Text == "正在读取财务凭证…") _status.Text = "";
        }
        catch (OperationCanceledException) when (!IsCurrent(ct)) { }
        catch (Exception error) when (error is HttpRequestException or OperationCanceledException or JsonException or InvalidOperationException)
        {
            if (!IsCurrent(ct)) return;
            _status.Text = error is InvalidOperationException
                ? error.Message : "操作结果暂未确认，请刷新核对后重试。";
        }
        finally
        {
            if (IsCurrent(ct)) { _busy = false; UpdateControls(); }
        }
    }

    private void UpdateControls()
    {
        var ready = !_busy && _lifetime is not null && IsCurrent(_lifetime.Token);
        _previous.IsEnabled = ready && _month > EarliestPayment;
        _next.IsEnabled = ready && _month < CurrentMonth();
        _refresh.IsEnabled = ready;
    }

    private static View Disclosure(string title, params View[] children)
    {
        var toggle = Action(title);
        var fields = new VerticalStackLayout { Spacing = 8, IsVisible = false };
        foreach (var child in children) fields.Add(child);
        toggle.Clicked += (_, _) => fields.IsVisible = !fields.IsVisible;
        return new VerticalStackLayout { Spacing = 8, Children = { toggle, fields } };
    }

    private static Button Action(string title) => new()
    {
        Text = title, FontSize = BusinessPageTypography.BodySize, MinimumHeightRequest = 44,
        HorizontalOptions = LayoutOptions.Start
    };
}
