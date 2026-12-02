using System.Globalization;
using System.Text.Json;
using eShop.ClientApp.Services.Identity;
using eShop.ClientApp.Services.Shops;
using eShop.PlatformBilling;

namespace eShop.ClientApp.Views;

public partial class PlatformExpensesView : ContentPageBase, IQueryAttributable
{
    private static readonly DateTime EarliestPayment = new(2000, 1, 1);
    private readonly ShopRegistrationService _service;
    private readonly CustomerContext _customers;
    private readonly VerticalStackLayout _setup = new() { Spacing = 12 };
    private readonly VerticalStackLayout _results = new() { Spacing = 12 };
    private readonly Label _monthLabel = BusinessPageTypography.Section("");
    private readonly Label _status = BusinessPageTypography.Body("");
    private readonly Grid _financeSurface = new();
    private readonly Button _previous = Action("上月");
    private readonly Button _next = Action("下月");
    private readonly Button _refresh = Action("刷新");
    private readonly AdminNavigationHost _host;
    private CancellationTokenSource _lifetime;
    private CustomerContext.Scope _account;
    private DateTime _month = CurrentMonth();
    private int _voucherPage = 1;
    private readonly bool _community;
    private string _section = "workbench";
    private int? _shopId;
    private string SectionKey => $"platform-finance-{_section}";

    public void ApplyQueryAttributes(IDictionary<string, object> query)
    {
        if (!_community && query.TryGetValue("financeSection", out var value) &&
            value is string section && section is "workbench" or "books" or "billing" or "receipts" or "expenses" or "reconciliation" or "close"
                or "ledger" or "statements" or "settlement-cycle" or "investor-package" or "journal" or "ledger-period")
            SetFinanceSection(section);
    }

    internal bool CanSwitchFinanceSection(string key) => !_community && AdminNavigationViewModel.IsPlatformFinanceSection(key);

    internal async Task SwitchFinanceSectionAsync(string key)
    {
        if (_busy || Shell.Current is not AppShell shell || !(shell.IsPlatformFinance || shell.IsPlatformAdmin)) return;
        SetFinanceSection(key["platform-finance-".Length..]);
        _voucherPage = 1;
        await MoveAsync(0);
    }

    private void SetFinanceSection(string section)
    {
        _section = section;
        _host.UpdateCurrentSection(SectionKey);
        var title = section switch
        {
            "books" => "建账与期初",
            "journal" => "记账凭证",
            "ledger-period" => "总账关账与归档",
            "ledger" => "账簿与试算",
            "statements" => "会计报表",
            "settlement-cycle" => "结算周期报告",
            "investor-package" => "投资人资料包",
            "billing" => "收费与出账",
            "receipts" => "收款与核销",
            "expenses" => "支出与责任中心",
            "reconciliation" => "对账与凭证",
            "close" => "月结与账本",
            _ => "财务工作台"
        };
        _host.SetPageHeader(title, "平台主体账套");
    }
    private bool _appeared;
    private bool _busy;

    public PlatformExpensesView(ShopRegistrationService service, CustomerContext customers)
        : this(service, customers, community: false) { }

    protected PlatformExpensesView(ShopRegistrationService service, CustomerContext customers, bool community)
    {
        _service = service;
        _customers = customers;
        _community = community;
        Title = community ? "小区财务" : "平台财务";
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
        _financeSurface.Add(new ScrollView
        {
            Content = new VerticalStackLayout { Padding = 16, Spacing = 12, Children = { _status, _setup, controls, _results } }
        });
        Content = _financeSurface;
        AdminNavigationHost.WrapChild(this, community ? "community-expenses" : SectionKey, true);
        _host = (AdminNavigationHost)Content;
        _previous.Clicked += async (_, _) => await MoveAsync(-1);
        _next.Clicked += async (_, _) => await MoveAsync(1);
        _refresh.Clicked += async (_, _) => await MoveAsync(0);
    }

    protected override async void OnAppearing()
    {
        base.OnAppearing();
        if (!_appeared)
        {
            _appeared = true;
            _customers.Changed += AccountChanged;
        }
        if (_community) _host.SetPageHeader(Title, "责任中心");
        else SetFinanceSection(_section);
        await ReloadForAccountAsync();
    }

    protected override void OnDisappearing()
    {
        _appeared = false;
        _customers.Changed -= AccountChanged;
        ClearAccountContent();
        base.OnDisappearing();
    }

    private void ClearAccountContent()
    {
        _lifetime?.Cancel();
        _lifetime?.Dispose();
        _lifetime = null;
        _busy = false;
        _setup.Clear();
        _results.Clear();
        UpdateControls();
    }

    private void AccountChanged() => Dispatcher.Dispatch(async () =>
    {
        if (_appeared && !_customers.IsCurrent(_account))
            await ReloadForAccountAsync();
    });

    private async Task ReloadForAccountAsync()
    {
        var account = _customers.Current.Scope;
        ClearAccountContent();
        _host.ClearAccess();
        if (account != _account)
        {
            _month = CurrentMonth();
            _shopId = null;
            _voucherPage = 1;
            ResetFinanceReportFilters();
        }
        _account = account;
        _monthLabel.Text = _month.ToString("yyyy-MM", CultureInfo.InvariantCulture);
        if (!account.IsAuthenticated)
        {
            _status.Text = "请登录后查看财务。";
            return;
        }

        _lifetime = new CancellationTokenSource();
        await MoveAsync(0);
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
        _headquartersAi?.Close();
        _month = target;
        if (offset != 0)
        {
            _voucherPage = 1;
            ResetFinanceRange();
        }
        _setup.Clear();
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
        _host.RefreshAccess();
        _setup.Clear();
        _results.Clear();
        if (Shell.Current is not AppShell active || !(_community ? active.IsPlatformAdmin || active.IsCommunityCaptain : active.IsPlatformAdmin || active.IsPlatformFinance))
        {
            _status.Text = "当前账号没有该财务权限。";
            if (Shell.Current is AppShell { CanMaintain: true } maintenance &&
                ReferenceEquals(maintenance.CurrentPage, this))
                await maintenance.GoToAsync("//Main/PlatformMaintenance");
            return;
        }
        if (_community)
        {
            var report = await _service.ReadDistrictExpensesAsync(month, ct);
            if (!IsCurrent(ct)) return;
            RenderDistricts(report);
            return;
        }
        await LoadPlatformSectionAsync(month, active.IsPlatformAdmin, ct);
    }

    private async Task LoadPlatformSectionAsync(string month, bool admin, CancellationToken ct)
    {
        switch (_section)
        {
            case "journal":
                await LoadNativeJournalAsync(month, admin, ct);
                break;
            case "ledger-period":
                await LoadNativePeriodAsync(month, admin, ct);
                break;
            case "ledger":
            case "statements":
            case "settlement-cycle":
            case "investor-package":
                await LoadFinanceReportAsync(month, ct);
                break;
            case "books":
                var opening = _service.ReadPlatformOpeningAsync(ct);
                var accounting = _service.ReadPlatformAccountingAsync(month, 1, ct);
                await Task.WhenAll(opening, accounting);
                if (IsCurrent(ct)) RenderBooks((await accounting).Header, await opening, admin);
                break;
            case "expenses":
                var centersTask = _service.ReadDistrictExpensesAsync(month, ct);
                var hqTask = admin ? _service.ReadHeadquartersExpensesAsync(month, ct) : Task.FromResult<PlatformExpenseBook>(null);
                await Task.WhenAll(centersTask, hqTask);
                var centers = await centersTask;
                var hq = await hqTask;
                if (!IsCurrent(ct)) return;
                if (hq is not null) RenderHeadquartersExpenses(centers.BankAccounts, hq);
                RenderDistricts(centers, canWrite: false);
                break;
            case "close":
                if (!admin)
                {
                    _results.Add(BusinessPageTypography.Body("月结状态与办理由平台管理员核对。"));
                    return;
                }
                var close = await _service.ReadPlatformLedgerMonthAsync(month, ct);
                if (!IsCurrent(ct)) return;
                _results.Add(BusinessPageTypography.Section(close.State switch
                {
                    "published" => "已发布",
                    "closed" => "已月结待发布",
                    "open" => "已导入明细，待月结",
                    _ => "未开始"
                }));
                _results.Add(BusinessPageTypography.Body($"收入 {Money(close.Revenue)} 元 · 成本 {Money(close.Cost)} 元 · 净收益 {Money(close.NetIncome)} 元"));
                _results.Add(BusinessPageTypography.Body($"覆盖店铺 {close.CoveredShops}/{close.EligibleShops} · 服务费率 {close.ServiceFeeRate:0.##%} · 明细 {close.LineCount} 行"));
                _results.Add(BusinessPageTypography.Body("月结办理和账本导出请使用网页「维护 → 平台财务 → 月结与账本」。"));
                break;
            default:
                await LoadFeesAsync(month, ct);
                break;
        }
    }

    private async Task LoadFeesAsync(string month, CancellationToken ct)
    {
        var fees = await _service.ReadPlatformFeeReportAsync(month, ct);
        if (!IsCurrent(ct)) return;
        if (_section == "workbench")
        {
            var total = fees.Total;
            _results.Add(BusinessPageTypography.Section("本月平台收费"));
            _results.Add(BusinessPageTypography.Body($"应收 {Money(total.Receivable)} 元 · 实收 {Money(total.Received)} 元 · 未收 {Money(total.Outstanding)} 元"));
            var customers = total.RegisteredCustomers is { } count ? $"{count} 人" : "仅管理员可见";
            _results.Add(BusinessPageTypography.Body($"开店 {total.OpenedShops} 家 · 注册客户 {customers} · 预计收费 {Money(total.Estimated)} 元"));
            _results.Add(BusinessPageTypography.Body($"销售待核对 {total.MissingSales} 家 · 工具费待确认 {total.MissingToolStatus} 家 · 出账后营收变化 {total.ChangedBillingBases} 家"));
            return;
        }
        PlatformFeeShop[] shops = fees.Districts.SelectMany(d => d.Shops).DistinctBy(s => s.Id).ToArray();
        var selected = Array.Find(shops, shop => shop.Id == _shopId);
        var picker = new Picker
        {
            Title = "筛选店铺",
            ItemsSource = new[] { "全部店铺" }.Concat(shops.Select(shop => $"{shop.Name}（{shop.Id}）"))
                .Concat(_shopId.HasValue && selected is null ? new[] { $"店铺 {_shopId}（本月无收费资料）" } : []).ToArray(),
            SelectedIndex = selected is not null ? Array.IndexOf(shops, selected) + 1 : _shopId.HasValue ? shops.Length + 1 : 0
        };
        if (_section != "billing")
        {
            var report = await _service.ReadPlatformAccountingAsync(month, _voucherPage, ct, _shopId);
            if (!IsCurrent(ct)) return;
            _results.Add(picker);
            AddAccounting(report, _section == "receipts");
        }
        else
        {
            _results.Add(picker);
            if (!_shopId.HasValue)
                _results.Add(PlatformFeeReportView.Section(fees, receipts: false));
            else if (selected is not null)
            {
                var district = fees.Districts.First(d => d.Shops.Any(shop => shop.Id == selected.Id));
                PlatformFeeReportView.ShowShops(_results, district with { Shops = [selected] }, "应收", receipts: false);
            }
            else _results.Add(BusinessPageTypography.Body("该店本月没有收费资料。"));
        }
        picker.SelectedIndexChanged += async (_, _) =>
        {
            if (_busy || !IsCurrent(ct) || picker.SelectedIndex < 0 || picker.SelectedIndex > shops.Length) return;
            _shopId = picker.SelectedIndex == 0 ? null : shops[picker.SelectedIndex - 1].Id;
            _voucherPage = 1;
            await MoveAsync(0);
        };
    }

    private void RenderBooks(PlatformFeeAccountingHeader header, PlatformOpeningStatus opening, bool admin)
    {
        _setup.Add(BusinessPageTypography.Section("1. 哪家公司作为签约主体？"));
        if (header.LegalName is null)
        {
            _setup.Add(BusinessPageTypography.Body("待确认。请按实际签约资料填写公司全称。"));
            if (admin) _setup.Add(AccountForm("确认签约主体", "实际签约公司全称", 160,
                (value, ct) => _service.RegisterHeadquartersExpenseAccountAsync(new(value, null), ct)));
        }
        else _setup.Add(BusinessPageTypography.Body($"已确认 · {header.LegalName}"));

        _setup.Add(BusinessPageTypography.Section("2. 用哪个银行账户收款？"));
        if (header.LegalName is null)
            _setup.Add(BusinessPageTypography.Body("先确认签约主体，再登记该公司的实际收付款账户。"));
        else
        {
            _setup.Add(BusinessPageTypography.Body(header.BankAccounts.Length == 0
                ? "请登记总部实际收付款账户。"
                : $"已登记 {header.BankAccounts.Length} 个总部银行账户"));
            foreach (var bank in header.BankAccounts) _setup.Add(BusinessPageTypography.Body(bank.Label));
            if (admin) _setup.Add(AccountForm("登记总部银行账户", "开户行简称和账户尾号", 80,
                (value, ct) => _service.RegisterHeadquartersExpenseAccountAsync(new(header.LegalName, value), ct)));
        }

        _setup.Add(BusinessPageTypography.Section("3. 开账日和期初余额核对好了吗？"));
        if (admin) _setup.Add(PlatformOpeningEditor.Create(opening, Today(), input => input.Confirm
            ? ConfirmAsync("确认财务期初", "请核对余额实际来源、完整性与开账日期。确认后期初记录不能覆盖。",
                ct => _service.SavePlatformOpeningAsync(input, ct))
            : SaveOpeningDraftAsync(input)));
        else _setup.Add(BusinessPageTypography.Body(opening.Record?.Confirmed == true ? "期初已确认。" : "期初待平台管理员确认。"));
    }

    private void RenderHeadquartersExpenses(PlatformFeeBankAccount[] banks, PlatformExpenseBook book)
    {
        _results.Add(BusinessPageTypography.Section("总部支出凭证"));
        _results.Add(BusinessPageTypography.Body($"总部当月已付支出 {Money(book.Total)} 元"));
        if (banks.Length > 0) _results.Add(ExpenseForm("hq", "总部", banks));
        else _results.Add(BusinessPageTypography.Body("请先在「建账与期初」登记总部实际付款账户。"));
    }

    private async Task SaveOpeningDraftAsync(PlatformOpeningInput input)
    {
        if (_busy || _lifetime is null || !IsCurrent(_lifetime.Token)) return;
        await RunAsync(async ct =>
        {
            await _service.SavePlatformOpeningAsync(input, ct);
            if (!IsCurrent(ct)) return;
            _status.Text = "期初草稿已保存。";
            await LoadAsync(ct);
        }, "正在保存草稿…");
    }

    private void AddAccounting(PlatformFeeAccountingReport report, bool receiptsOnly)
    {
        var totals = report.Totals;
        var balanced = totals.Discrepancies == 0 &&
            totals.LedgerBalance == totals.Outstanding - totals.CustomerCredit + totals.GroupBuyingOutstanding;
        _results.Add(BusinessPageTypography.Section("交易服务费与工具费对账"));
        _results.Add(BusinessPageTypography.Body(balanced
            ? "收费单据与账套凭证金额一致。"
            : "凭证与账单金额或余额有差异，请核对。"));
        _results.Add(BusinessPageTypography.Body(
            $"应收 {Money(totals.Receivable)} 元 · 实收 {Money(totals.Received)} 元 · 未收 {Money(totals.Outstanding)} 元"));
        if (totals.CustomerCredit > 0)
            _results.Add(BusinessPageTypography.Body($"商户贷方余额 {Money(totals.CustomerCredit)} 元"));
        if (totals.LegacyReceipts > 0)
            _results.Add(BusinessPageTypography.Body($"有 {totals.LegacyReceipts} 笔历史到账待归集银行账户。"));
        _results.Add(BusinessPageTypography.Section("集采服务费"));
        _results.Add(BusinessPageTypography.Body(
            $"应收 {Money(totals.GroupBuyingReceivable)} 元 · 实收 {Money(totals.GroupBuyingReceived)} 元 · 未收 {Money(totals.GroupBuyingOutstanding)} 元"));
        if (!receiptsOnly)
        {
            _results.Add(BusinessPageTypography.Section("收费及核销科目汇总"));
            _results.Add(BusinessPageTypography.Body($"应收账款净余额（含集采服务费） {Money(totals.LedgerBalance)} 元"));
            foreach (var account in report.Accounts)
                _results.Add(BusinessPageTypography.Body(
                    $"{account.Code} {account.Name} · 借 {Money(account.Debit)} 元 · 贷 {Money(account.Credit)} 元"));
            if (report.Accounts.Length > 0)
                _results.Add(BusinessPageTypography.Section(
                    $"合计 · 借 {Money(report.Accounts.Sum(a => a.Debit))} 元 · 贷 {Money(report.Accounts.Sum(a => a.Credit))} 元"));
        }
        _results.Add(BusinessPageTypography.Section(receiptsOnly ? "到账与待核销集采账单" : "收费与核销凭证"));
        var vouchers = receiptsOnly
            ? report.Vouchers.Where(voucher => voucher.Kind == "receipt" || voucher.GroupBuyingOutstanding is > 0).ToArray()
            : report.Vouchers;
        if (vouchers.Length == 0)
            _results.Add(BusinessPageTypography.Body("本页没有符合条件的凭证。"));
        foreach (var voucher in vouchers)
        {
            var isBill = voucher.Kind == "bill";
            var amount = isBill ? voucher.TransactionFee + voucher.ToolFee + voucher.GroupBuyingFee : voucher.CashAmount;
            var reason = voucher.CampaignId.HasValue ? "集采服务费" : "平台收费";
            _results.Add(BusinessPageTypography.Body(
                $"PFV-{voucher.Id} · {voucher.PostingDate:yyyy-MM-dd} · {voucher.ShopName}\n" +
                $"{reason}{(isBill ? "出账" : "核销")} {Money(amount)} 元 · {voucher.Reference}"));
            if (receiptsOnly && voucher.CampaignId is { } campaign && voucher.GroupBuyingOutstanding is > 0 && report.Header.BankAccounts.Length > 0)
                _results.Add(GroupReceiptForm(voucher, campaign, report.Header.BankAccounts));
        }
        if (_voucherPage > 1)
        {
            var previous = Action("上一页凭证");
            previous.Clicked += async (_, _) => await MoveVoucherPageAsync(-1);
            _results.Add(previous);
        }
        if (report.HasNextPage)
        {
            var next = Action("下一页凭证");
            next.Clicked += async (_, _) => await MoveVoucherPageAsync(1);
            _results.Add(next);
        }
    }

    private async Task MoveVoucherPageAsync(int offset)
    {
        if (_busy || _lifetime is null || !IsCurrent(_lifetime.Token)) return;
        _voucherPage += offset;
        await MoveAsync(0);
    }

    private View GroupReceiptForm(PlatformFeeVoucher voucher, long campaign, PlatformFeeBankAccount[] banks)
    {
        var picker = new Picker { Title = "选择实际收款账户", ItemsSource = banks.Select(b => b.Label).ToArray() };
        var first = voucher.PostingDate.ToDateTime(TimeOnly.MinValue);
        var date = new DatePicker { MinimumDate = first, MaximumDate = Today(), Date = Today() };
        var reference = new Entry { Placeholder = "银行到账流水编号", MaxLength = 200 };
        var amount = new Entry { Placeholder = "实收金额（元）", Keyboard = Keyboard.Numeric };
        var save = Action("核对并核销");
        save.Clicked += async (_, _) =>
        {
            var number = reference.Text?.Trim();
            if (picker.SelectedIndex < 0 || date.Date is not { } received || string.IsNullOrEmpty(number) ||
                !PlatformOpeningEditor.TryReadAmount(amount.Text, false, out var paid) || paid <= 0 ||
                paid > voucher.GroupBuyingOutstanding)
            {
                _status.Text = "请核对到账账户、日期、流水号和金额，核销不得超过未收金额。";
                return;
            }
            var bank = banks[picker.SelectedIndex];
            await ConfirmAsync("核对集采到账",
                $"{voucher.ShopName} · {voucher.Reference}\n{received:yyyy-MM-dd} · {bank.Label} · {number}\n核销 {Money(paid)} 元",
                ct => _service.RecordPlatformGroupBuyingReceiptAsync(campaign, voucher.ShopId,
                    new(number, paid, DateOnly.FromDateTime(received), bank.Id), ct));
        };
        return Disclosure($"核销 {voucher.ShopName} 集采账单 · 未收 {Money(voucher.GroupBuyingOutstanding.GetValueOrDefault())} 元",
            picker, BusinessPageTypography.Body("实际到账日期"), date, reference, amount, save);
    }

    private void RenderDistricts(PlatformResponsibilityReport report, bool canWrite = true)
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
            if (!canWrite || scope is null) continue;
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

public sealed class CommunityExpensesView(ShopRegistrationService service, CustomerContext customers)
    : PlatformExpensesView(service, customers, community: true);
