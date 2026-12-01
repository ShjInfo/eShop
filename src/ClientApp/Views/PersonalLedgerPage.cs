using System.Collections.ObjectModel;
using System.Globalization;
using System.Text.Json;
using eShop.ClientApp.Services.Identity;
using eShop.ClientApp.Services.PersonalLedger;
using eShop.ClientApp.Services.Pos;

namespace eShop.ClientApp.Views;

public sealed partial class PersonalLedgerPage : ContentPage
{
    private readonly CustomerContext _customers;
    private readonly IPosMemberCheckoutService _platform;
    private readonly LedgerSyncService _sync;
    private readonly Services.Shops.ShopRegistrationService _ai;
    private readonly Grid _surface = new();
    private readonly Label _syncStatus = new() { FontSize = 12, TextColor = Colors.Gray };
    private LedgerConflict[] _conflicts = [];
    private readonly LedgerStore _store;
    private readonly LedgerPhotoStore _photos;
    private readonly LedgerCategoryStore _categoryStore;
    private LedgerCategorySettings _categories = LedgerCategorySettings.Default;
    private readonly LedgerPrivacy _privacy;
    private readonly CustomerContext.Scope _openedScope;
    private bool _visible;
    private readonly Label _summary = BusinessPageTypography.Body("");
    private readonly Label _notice = BusinessPageTypography.Body("");
    private readonly ObservableCollection<LedgerEntry> _rows = [];
    private readonly LedgerPagination<LedgerEntry> _pages = new(30);
    private Dictionary<string, string> _originalCategories = [];
    private readonly VerticalStackLayout _actions = new() { Spacing = 8 };
    private readonly Entry _month = new() { Placeholder = "月份，例如 2026-11", FontSize = 14, WidthRequest = 145 };
    private readonly Entry _search = new() { Placeholder = "搜索交易对方、分类或备注", FontSize = 14 };
    private List<LedgerEntry> _entries = [];
    private CustomerContext.Scope _scope;
    private bool _busy;

    public PersonalLedgerPage(CustomerContext customers, IPosMemberCheckoutService platform, LedgerSyncService sync, Services.Shops.ShopRegistrationService ai,
        LedgerStore store = null, LedgerPhotoStore photos = null, LedgerCategoryStore categories = null, LedgerPrivacy privacy = null)
    {
        _customers = customers; _platform = platform; _sync = sync; _ai = ai;
        _store = store ?? new(Path.Combine(FileSystem.AppDataDirectory, "personal-ledger"));
        _photos = photos ?? new(Path.Combine(FileSystem.AppDataDirectory, "personal-ledger-photos"));
        _categoryStore = categories ?? new(Path.Combine(FileSystem.AppDataDirectory, "personal-ledger-categories"));
        _openedScope = customers.Current.Scope;
        _privacy = privacy ?? LedgerPrivacyGate.ForOwner(LedgerSyncService.Owner(_openedScope));
        LedgerPrivacyGate.Register(_privacy);
        _privacy.Changed += () => Dispatcher.Dispatch(async () =>
        {
            SetCommandMenuVisible(false); UpdateCommandAvailability();
            if (_privacy.IsLocked) { _aiLifetime?.Cancel(); ResetLoadedRows(); _summary.Text = ""; }
            else if (_visible && _customers.IsCurrent(_openedScope)) await RunAsync(async () =>
            { await _sync.ResumeAsync(); _syncStatus.Text = _sync.Status; await LoadAsync(); });
        });
        Title = "小账本";
        BusinessPageTypography.ApplyPageTitle(this);
        AutomationId = "PersonalLedgerPage";
        _summary.TextColor = Color.FromArgb("#19332C");
        _notice.IsVisible = false;
        _notice.PropertyChanged += (_, args) => { if (args.PropertyName == "Text") _notice.IsVisible = !string.IsNullOrWhiteSpace(_notice.Text); };
        _month.Text = DateTime.Now.ToString("yyyy-MM", CultureInfo.InvariantCulture);
        _month.TextChanged += (_, _) => Render();
        _search.TextChanged += (_, _) => Render();
        var commands = new LedgerCommands(
            Manual: Action("手工记账", () => EditAsync()), Import: Action("导入账单", ImportAsync),
            Sms: Action("银行短信记账", SmsAsync),
            Platform: Action("读取平台消费", PlatformAsync), Export: Action("导出全部流水", ExportAsync),
            Sync: Action("多端同步", SyncSettingsAsync),
            WebCalendar: Action("网页消费日历", WebCalendarSettingsAsync),
            Statistics: Action("统计与导出", StatisticsAsync),
            Ai: AiEntry(),
            Help: Action("使用说明", () => DisplayAlertAsync("小账本", "账本仅保存在本机，按账号和后端环境隔离，不会改变订单或店铺账务。请在操作菜单中定期创建完整加密备份；卸载或清除应用数据会丢失本机账本。\n\n在微信或支付宝中导出交易明细，解压后选择 CSV/XLSX 文件。支持 UTF-8 和 GB18030 CSV。导入先预览，重复交易单号会跳过，同日同金额的疑似重复项默认不勾选。无交易单号时使用日期、金额和内容去重，请核对同内容的多笔付款。\n\n平台消费读取本人在目录内门店已确认的消费，不包含未付款和模拟交易。退款、取消等状态需核对补记；原支出可点击“记退款”；已记成收入的退款可编辑改为“退款”并选择原支出，退款抵减原分类支出。\n\n不计收支的转账、提现等保留流水，不计入收支合计。不同币种分别汇总，收支差额不代表账户余额。导出的 CSV 可重新导入恢复。", "知道了")));
        BuildHomeLayout(commands);
        LedgerPrivacyGate.Attach(this, _privacy, root: true, headerAction: CreateCommandMenuButton);
    }

    private Button Action(string title, Func<Task> action)
    {
        var button = new Button { Text = title, FontSize = 14, MinimumHeightRequest = 44, Margin = new Thickness(0, 0, 6, 4),
            BackgroundColor = Color.FromArgb("#EDF4F1"), TextColor = Color.FromArgb("#245B50"), CornerRadius = 9, Padding = new Thickness(12, 8) };
        button.Clicked += async (_, _) => await RunAsync(action);
        return button;
    }

    protected override async void OnAppearing()
    {
        base.OnAppearing();
        _visible = true;
        _customers.Changed += CustomerChanged;
        _sync.Changed += SyncChanged;
        LedgerStore.Changed += StoreChanged;
        LedgerPhotoStore.Changed += StoreChanged;
        await RunAsync(async () =>
        {
            await _privacy.InitializeAsync();
            if (_privacy.IsLocked) return;
            await _sync.ResumeAsync(); _syncStatus.Text = _sync.Status;
            await LoadAsync();
        });
    }
    protected override void OnDisappearing()
    { _visible = false; SetCommandMenuVisible(false); _aiLifetime?.Cancel(); _customers.Changed -= CustomerChanged; _sync.Changed -= SyncChanged; LedgerStore.Changed -= StoreChanged; LedgerPhotoStore.Changed -= StoreChanged; base.OnDisappearing(); }
    private void SyncChanged() => Dispatcher.Dispatch(() => { _syncStatus.Text = _sync.Status; });
    private void StoreChanged(string owner)
    {
        if (_scope is null || owner != Owner || _privacy.IsLocked) return;
        Dispatcher.Dispatch(async () => { if (_customers.IsCurrent(_scope)) await RunAsync(LoadAsync); });
    }
    private void CustomerChanged() => Dispatcher.Dispatch(() =>
    {
        if (_scope is not null && !_customers.IsCurrent(_scope))
        { SetCommandMenuVisible(false); _privacy.Lock(); _aiLifetime?.Cancel(); _entries.Clear(); ResetLoadedRows(); _summary.Text = ""; _listCaption.Text = "流水"; _notice.Text = "账号或环境已切换，请重新打开小账本。"; }
    });
    private string Owner => LedgerSyncService.Owner(_openedScope);
    private void CheckScope()
    {
        if (_scope is null || !_scope.IsAuthenticated || !_customers.IsCurrent(_scope) || !_customers.IsCurrent(_openedScope))
            throw new InvalidOperationException("请先登录；账号或环境切换后，请重新打开小账本。");
        _privacy.Check();
    }
    private async Task RunAsync(Func<Task> action)
    {
        if (_busy) return;
        _busy = true; _actions.IsEnabled = false; UpdateCommandAvailability();
        try { await action(); }
        catch (Exception error)
        {
            _notice.Text = error is FormatException or InvalidOperationException ? error.Message : "操作未完成，请检查文件或网络后重试；原有账本已保留。";
            System.Diagnostics.Debug.WriteLine($"[Ledger] {error.GetType().Name}");
#if DEBUG
            System.Diagnostics.Debug.WriteLine($"[LedgerStack] {error.StackTrace}");
#endif
        }
        finally { _busy = false; _actions.IsEnabled = true; UpdateCommandAvailability(); }
    }
    private async Task LoadAsync()
    {
        if (_scope != _customers.Current.Scope) _notice.Text = "";
        _scope = _customers.Current.Scope;
        _entries.Clear(); ResetLoadedRows(); _summary.Text = "";
        CheckScope();
        var snapshot = await _store.SnapshotAsync(Owner);
        _categories = await _categoryStore.ReadAsync(Owner);
        CheckScope();
        var groups = snapshot.Records.GroupBy(x => x.Id).ToArray();
        _entries = groups.Where(x => x.Select(y => y.Entry).Distinct().Count() == 1 && x.First().Entry is not null).Select(x => x.First().Entry).ToList();
        _conflicts = groups.Where(x => x.Select(y => y.Entry).Distinct().Count() > 1).Select(x => new LedgerConflict(x.Key, x.ToArray())).ToArray();
        Render();
    }

    private void Render()
    {
        ResetLoadedRows(); _summary.Text = "";
        _listCaption.Text = "流水"; _validationNotice.IsVisible = false;
        if (_scope is null || !_customers.IsCurrent(_scope)) return;
        if (_conflicts.Length > 0)
        {
            _listAlerts.Add(BusinessPageTypography.Body($"有 {_conflicts.Length} 笔多端修改冲突，暂不计入收支合计。请选择要保留的版本。"));
            _listAlerts.Add(Action("处理同步冲突", ResolveConflictsAsync));
        }
        var month = _month.Text?.Trim() ?? "";
        if (month.Length > 0 && !DateTime.TryParseExact(month, "yyyy-MM", CultureInfo.InvariantCulture, DateTimeStyles.None, out _))
        { _validationNotice.Text = "请输入 yyyy-MM 格式的月份，或清空查看全部。"; _validationNotice.IsVisible = true; return; }
        string search = _search.Text?.Trim() ?? "";
        _originalCategories = _entries.Where(x => x.Direction == "支出").ToDictionary(x => x.Id, x => x.Category);
        string Category(LedgerEntry entry) => EntryCategory(entry);
        var filtered = _entries.Where(x => (month.Length == 0 || x.OccurredAt.ToString("yyyy-MM", CultureInfo.InvariantCulture) == month) &&
            (search.Length == 0 || $"{x.Counterparty} {Category(x)} {x.Note} {x.Source}".Contains(search, StringComparison.CurrentCultureIgnoreCase)))
            .OrderByDescending(x => x.OccurredAt).ToArray();
        _listCaption.Text = $"{(month.Length == 0 ? "全部月份" : month)} · {filtered.Length} 笔" + (search.Length > 0 ? " · 已筛选" : "");
        string refundIssue = null;
        try { LedgerRefunds.Validate(_entries); } catch (FormatException ex) { refundIssue = ex.Message; }
        _validationNotice.Text = refundIssue; _validationNotice.IsVisible = refundIssue is not null;
        _summary.Text = refundIssue ?? ($"{(month.Length == 0 ? "全部" : month)} · {filtered.Length} 笔\n" + string.Join("\n", filtered.GroupBy(x => x.Currency).Select(g =>
        {
            var income = g.Where(x => x.Direction == "收入").Sum(x => x.Amount);
            var refund = g.Where(x => x.Direction == "退款").Sum(x => x.Amount);
            var expense = g.Where(x => x.Direction == "支出").Sum(x => x.Amount) - refund;
            return $"{g.Key}  收入 {income:0.00}  净支出 {expense:0.00}  差额 {income - expense:0.00}" + (refund > 0 ? $"\n已抵减退款 {refund:0.00}" : "");
        })));
        _pages.Reset(filtered); LoadNextRows();
        if (_rows.Count > 0) _rowList?.ScrollTo(0, position: ScrollToPosition.Start, animate: false);
    }

    private async Task EditAsync(LedgerEntry existing = null, bool newDraft = false, Func<LedgerEntry, Task<string>> afterSaved = null)
    {
        CheckScope();
        var scope = _scope;
        var observed = existing is null || newDraft ? [] : await _store.RevisionsAsync(Owner, existing.Id);
        CheckScope();
        if (existing is not null && !newDraft && (observed.Length == 0 || observed.Any(x => x.Entry != existing)))
            throw new InvalidOperationException("流水已在其他设备更新，请刷新后再编辑。");
        var date = new DatePicker { Date = existing?.OccurredAt.Date ?? DateTime.Today, Format = "yyyy-MM-dd", FontSize = 14 };
        var time = new TimePicker { Time = existing?.OccurredAt.TimeOfDay ?? DateTime.Now.TimeOfDay, Format = "HH:mm", FontSize = 14 };
        var direction = new Picker { Title = "收支类型", ItemsSource = new[] { "支出", "收入", "不计收支", "退款" }, SelectedItem = existing?.Direction ?? "支出", FontSize = 14 };
        direction.Title = null;
        var amount = new Entry { Placeholder = "金额或算式，例如 (12.5×3)+8", Keyboard = Keyboard.Default, Text = existing?.Amount.ToString("0.00", CultureInfo.InvariantCulture), FontSize = 14, MaxLength = 200 };
        var calculated = BusinessPageTypography.Body("");
        void Calculate()
        {
            if (string.IsNullOrWhiteSpace(amount.Text)) { calculated.Text = "支持四则运算与括号，结果保留两位小数。"; return; }
            try { calculated.Text = $"计算金额：{LedgerAmountExpression.Evaluate(amount.Text):0.00}"; }
            catch (FormatException ex) { calculated.Text = ex.Message; }
        }
        amount.TextChanged += (_, _) => Calculate(); Calculate();
        var currency = new Entry { Placeholder = "币种", Text = existing?.Currency ?? "CNY", FontSize = 14, MaxLength = 3 };
        var category = new Entry { Placeholder = "分类，例如餐饮、交通、退款", Text = existing?.Category, FontSize = 14, MaxLength = 50 };
        var party = new Entry { Placeholder = "交易对方", Text = existing?.Counterparty, FontSize = 14, MaxLength = 200 };
        var note = new Editor { Placeholder = "备注", Text = existing?.Note, FontSize = 14, AutoSize = EditorAutoSizeOption.TextChanges, MaxLength = 2000 };
        var error = BusinessPageTypography.Body("");
        var page = new ContentPage { Title = newDraft ? "核对短信记账" : existing is null ? "手工记账" : "编辑流水" };
        if (newDraft && existing?.Direction == "退款") page.Title = "记退款";
        string refundOf = existing?.RefundOf ?? "";
        var refundInfo = BusinessPageTypography.Body("");
        var refundButton = Action("选择／更换原支出", async () =>
        {
            await SelectExpenseAsync(existing?.Id, selected =>
            {
                refundOf = selected.Id; currency.Text = selected.Currency; category.Text = selected.Category;
                refundInfo.Text = $"原支出：{selected.OccurredAt:yyyy-MM-dd} {selected.Counterparty} {selected.Currency} {selected.Amount:0.00}\n可退余额：{LedgerRefunds.Remaining(selected, _entries, existing?.Id):0.00}";
            });
        });
        if (refundOf.Length > 0 && _entries.FirstOrDefault(x => x.Id == refundOf) is { } original)
        {
            category.Text = original.Category;
            refundInfo.Text = $"原支出：{original.OccurredAt:yyyy-MM-dd} {original.Counterparty} {original.Currency} {original.Amount:0.00}\n可退余额：{LedgerRefunds.Remaining(original, _entries, existing?.Id):0.00}";
        }
        var refundPanel = new VerticalStackLayout { Spacing = 6, Children = { refundInfo, refundButton,
            new Label { Text = "仅记已实际收到的退款。多次退款累计不能超过原支出；按退款发生日抵减原分类支出，不计普通收入。", FontSize = 12, TextColor = Colors.Gray } } };
        void RefundMode() { bool refund = direction.SelectedItem?.ToString() == "退款"; refundPanel.IsVisible = refund; category.IsEnabled = !refund; currency.IsEnabled = !refund; }
        direction.SelectedIndexChanged += (_, _) => RefundMode(); RefundMode();
        var suggestions = _categories.Suggestions(_entries);
        var quick = new VerticalStackLayout { Spacing = 4, Children = { CategoryButtons(category, suggestions.Take(12)) } };
        if (suggestions.Length > 12)
        {
            bool expanded = false;
            Button toggle = null;
            toggle = Action("展开全部分类", () =>
            {
                CheckScope(); expanded = !expanded; quick.Children[0] = CategoryButtons(category, expanded ? suggestions : suggestions.Take(12));
                toggle.Text = expanded ? "收起分类" : "展开全部分类"; return Task.CompletedTask;
            });
            quick.Add(toggle);
        }
        quick.IsVisible = direction.SelectedItem?.ToString() != "退款";
        direction.SelectedIndexChanged += (_, _) => quick.IsVisible = direction.SelectedItem?.ToString() != "退款";
        var attachments = (existing?.Attachments ?? []).ToList();
        var stagedPhotos = new Dictionary<string, LedgerPhoto>();
        var photoList = new VerticalStackLayout { Spacing = 8 };
        void RenderPhotos()
        {
            photoList.Clear();
            foreach (var attachment in attachments.ToArray())
            {
                photoList.Add(BusinessPageTypography.Body($"{attachment.Name} · {attachment.Length / 1024:N0} KB"));
                photoList.Add(new HorizontalStackLayout { Spacing = 8, Children =
                {
                    Action(stagedPhotos.ContainsKey(attachment.Hash) || _photos.Exists(Owner, attachment) ? "查看" : "凭据待同步", () =>
                        ViewPhotoAsync(attachment, stagedPhotos.GetValueOrDefault(attachment.Hash)?.Bytes)),
                    Action("重新裁剪", async () =>
                    {
                        CheckScope(); var original = stagedPhotos.GetValueOrDefault(attachment.Hash) ?? await _photos.ReadAsync(Owner, attachment);
                        var changed = await CropPhotoAsync(original.Bytes, scope);
                        if (changed is null) return;
                        var next = LedgerPhotoStore.Prepare(changed, $"凭据-{DateTime.Now:yyyyMMdd-HHmmss}.jpg");
                        CheckScope(); stagedPhotos[next.Attachment.Hash] = next; attachments.Remove(attachment); attachments.Add(next.Attachment); RenderPhotos();
                    }),
                    Action("移除", () => { CheckScope(); attachments.Remove(attachment); RenderPhotos(); return Task.CompletedTask; })
                }});
            }
        }
        async Task PickPhoto(bool camera)
        {
            CheckScope();
            if (attachments.Count >= 5) throw new FormatException("每笔流水最多关联 5 张凭据照片。");
            if (camera && !MediaPicker.Default.IsCaptureSupported) throw new InvalidOperationException("本设备暂不支持拍照，请从相册选择凭据。");
            var options = new MediaPickerOptions { Title = "选择原始凭据", SelectionLimit = 1, MaximumWidth = 2400, MaximumHeight = 2400,
                CompressionQuality = 95, RotateImage = true, PreserveMetaData = false };
            var file = camera ? await MediaPicker.Default.CapturePhotoAsync(options) : (await MediaPicker.Default.PickPhotosAsync(options)).FirstOrDefault();
            if (file is null) return; await ResumeAfterPickerAsync(page);
            await using var input = await file.OpenReadAsync(); using var bytes = new MemoryStream();
            var block = new byte[81920]; int read;
            while ((read = await input.ReadAsync(block)) > 0)
            {
                if (bytes.Length + read > 20 * 1024 * 1024) throw new FormatException("照片超过 20 MB，请先压缩后选择。");
                bytes.Write(block, 0, read);
            }
            var cropped = await CropPhotoAsync(bytes.ToArray(), scope);
            if (cropped is null) return; CheckScope();
            var photo = LedgerPhotoStore.Prepare(cropped, $"凭据-{DateTime.Now:yyyyMMdd-HHmmss}.jpg");
            var descriptor = photo.Attachment; stagedPhotos[descriptor.Hash] = photo;
            CheckScope(); if (!attachments.Any(x => x.Hash == descriptor.Hash)) attachments.Add(descriptor); RenderPhotos();
        }
        RenderPhotos();
        var entrySeed = existing ?? new LedgerEntry();
        var save = new Button { Text = "保存", FontSize = 14, MinimumHeightRequest = 44 };
        save.Clicked += async (_, _) =>
        {
            save.IsEnabled = false;
            try
            {
                if (!_customers.IsCurrent(scope)) throw new InvalidOperationException("账号已切换，请关闭后重新打开账本。");
                var value = LedgerAmountExpression.Evaluate(amount.Text);
                var entry = entrySeed with { OccurredAt = (date.Date ?? DateTime.Today).Date + (time.Time ?? TimeSpan.Zero),
                    Direction = direction.SelectedItem?.ToString() ?? "", Amount = value, Currency = currency.Text?.Trim().ToUpperInvariant() ?? "",
                    Category = string.IsNullOrWhiteSpace(category.Text) ? "其他" : category.Text.Trim(), Counterparty = party.Text?.Trim() ?? "", Note = note.Text?.Trim() ?? "", Attachments = attachments.ToArray(),
                    RefundOf = direction.SelectedItem?.ToString() == "退款" ? refundOf : "" };
                entry.Validate();
                CheckScope();
                foreach (var attachment in attachments)
                    if (stagedPhotos.TryGetValue(attachment.Hash, out var photo)) { await _photos.SaveAsync(Owner, photo); CheckScope(); }
                int saved = existing is null || newDraft ? await _store.AddAsync(Owner, [entry]) : await _store.SaveObservedAsync(Owner, entry.Id, entry, observed);
                if (!_customers.IsCurrent(scope)) return;
                await Navigation.PopAsync(); await LoadAsync(); _notice.Text = saved == 0 ? "这笔流水已存在或曾被删除，本次未重复记账。" : "流水已保存到本机。";
                if (saved > 0 && afterSaved is not null) _notice.Text += "\n" + await afterSaved(entry);
            }
            catch (Exception ex) { error.Text = ex is FormatException or InvalidOperationException ? ex.Message : "保存失败，请重试。"; }
            finally { save.IsEnabled = true; }
        };
        static View Field(string label, View field) => new VerticalStackLayout { Spacing = 4, Children = { BusinessPageTypography.Body(label), field } };
        var when = new Grid { ColumnSpacing = 12, ColumnDefinitions = { new ColumnDefinition(GridLength.Star), new ColumnDefinition(GridLength.Star) } };
        when.RowDefinitions.Add(new RowDefinition(GridLength.Auto)); when.RowDefinitions.Add(new RowDefinition(GridLength.Auto)); when.RowSpacing = 10;
        var dateField = Field("发生日期", date); var timeField = Field("发生时间", time);
        when.Add(dateField); when.Add(timeField, 1);
        var kind = new Grid { ColumnSpacing = 12, ColumnDefinitions = { new ColumnDefinition(GridLength.Star), new ColumnDefinition(GridLength.Star) } };
        kind.Add(Field("收支类型", direction)); kind.Add(Field("币种", currency), 1);
        var operators = new HorizontalStackLayout { Spacing = 4 };
        foreach (string op in new[] { "+", "−", "×", "÷", "(", ")" })
        {
            var key = new Button { Text = op, FontSize = 14, WidthRequest = 38, MinimumHeightRequest = 44, Padding = 4,
                BackgroundColor = Color.FromArgb("#EDF4F1"), TextColor = Color.FromArgb("#245B50") };
            key.Clicked += (_, _) =>
            {
                int cursor = Math.Clamp(amount.CursorPosition, 0, amount.Text?.Length ?? 0);
                var text = amount.Text ?? ""; int selected = Math.Clamp(amount.SelectionLength, 0, text.Length - cursor);
                amount.Text = text.Remove(cursor, selected).Insert(cursor, op); amount.CursorPosition = cursor + op.Length; amount.Focus();
            };
            operators.Add(key);
        }
        var form = new VerticalStackLayout { Padding = 16, Spacing = 14, HorizontalOptions = LayoutOptions.Center, Children =
        { BusinessPageTypography.Section("基本信息"), when, kind, refundPanel, Field("金额／算式", amount), operators, calculated,
            Field("分类", category), quick, Field("交易对方", party), Field("备注", note),
            BusinessPageTypography.Section("原始凭据"),
            new HorizontalStackLayout { Spacing = 8, Children = { Action("拍照", () => PickPhoto(true)), Action("从相册选择", () => PickPhoto(false)) } },
            new Label { Text = "每笔最多 5 张。选图后先裁剪压缩，保存后关联。", FontSize = 12, TextColor = Colors.Gray }, photoList, error, save } };
        save.BackgroundColor = Color.FromArgb("#176C5F"); save.TextColor = Colors.White;
        page.SizeChanged += (_, _) =>
        {
            if (page.Width <= 0) return; form.WidthRequest = Math.Min(720, page.Width);
            bool wide = page.Width >= 600;
            Grid.SetColumnSpan(dateField, wide ? 1 : 2); Grid.SetColumnSpan(timeField, wide ? 1 : 2);
            Grid.SetColumn(timeField, wide ? 1 : 0); Grid.SetRow(timeField, wide ? 0 : 1);
        };
        page.Content = new ScrollView { Content = form };
        GuardPage(page, scope);
        await Navigation.PushAsync(page);
    }

    private async Task SmsAsync()
    {
        CheckScope(); var scope = _scope;
        var page = new ContentPage { Title = "银行短信记账" };
        var input = new Editor { Placeholder = "在这里粘贴一条银行交易短信", MaxLength = 4000, AutoSize = EditorAutoSizeOption.TextChanges, FontSize = 14, MinimumHeightRequest = 160 };
        var error = BusinessPageTypography.Body("");
        var ai = new Switch { IsToggled = false, AutomationId = "LedgerSmsAiSwitch" };
        var parse = new Button { Text = "解析并核对", FontSize = 14, MinimumHeightRequest = 44,
            BackgroundColor = Color.FromArgb("#176C5F"), TextColor = Colors.White };
        parse.Clicked += async (_, _) =>
        {
            parse.IsEnabled = false;
            try
            {
                CheckScope();
                if (ai.IsToggled)
                {
                    string original = input.Text ?? "";
                    string redacted = eShop.Platform.AI.LedgerRecognitionValidation.Redact(original);
                    await RecognitionConsentAsync("sms", "银行短信", [], redacted,
                        response => ReviewRecognizedSmsAsync(original, response.Rule, response.RequestId));
                    return;
                }
                var draft = LedgerSmsParser.Parse(input.Text, DateTime.Now);
                var snapshot = await _store.SnapshotAsync(Owner); CheckScope();
                if (snapshot.Records.Any(x => x.Id == draft.Entry.Id || x.Id == LedgerSmsParser.LegacyId(input.Text, draft.Entry.OccurredAt)))
                { error.Text = "这条短信已经录入，或对应流水曾被删除，本次不会重复记账。"; return; }
                var possible = snapshot.Records.Where(x => x.Entry is not null && LedgerEntry.PossibleDuplicate(x.Entry, draft.Entry)).Select(x => x.Entry).Distinct().Take(5).ToArray();
                string review = string.Join("\n", draft.Warnings) + "\n\n" + draft.Entry.Display;
                if (possible.Length > 0) review += "\n\n已有疑似相同流水，请核对：\n" + string.Join("\n\n", possible.Select(x => x.Display));
                bool proceed = await page.DisplayAlertAsync(possible.Length > 0 ? "发现疑似重复" : "核对识别结果", review,
                    possible.Length > 0 ? "仍需新增，继续核对" : "继续填写", possible.Length > 0 ? "已记过／取消" : "取消");
                if (!proceed) return; CheckScope();
                await EditAsync(draft.Entry, newDraft: true);
            }
            catch (Exception ex) { error.Text = ex is FormatException or InvalidOperationException ? ex.Message : "短信暂时无法解析，请检查内容或改用手工记账。"; }
            finally { parse.IsEnabled = true; }
        };
        page.Content = new ScrollView { Content = new VerticalStackLayout { Padding = 16, Spacing = 12, Children =
        { BusinessPageTypography.Body("在本机解析已完成的银行交易通知。金额、日期和收支类型需人工核对，确认保存后才记入。验证码、余额和信用卡额度不会作为消费金额。"),
            input, Field("AI辅助识别 · 默认关闭", ai), parse, Action("改用手工记账", () => EditAsync()), error } } };
        GuardPage(page, scope); await Navigation.PushAsync(page);
    }

    private async Task<byte[]> CropPhotoAsync(byte[] bytes, CustomerContext.Scope scope)
    {
        CheckScope();
        var crop = new LedgerPhotoCropPage(bytes); GuardPage(crop, scope);
        await Navigation.PushAsync(crop);
        var result = await crop.Result;
        if (!_customers.IsCurrent(scope)) throw new InvalidOperationException("账号已切换，请重新打开账本。");
        return result;
    }

    private async Task ViewPhotoAsync(LedgerAttachment attachment, byte[] staged = null)
    {
        CheckScope(); var scope = _scope;
        if (staged is null && !_photos.Exists(Owner, attachment)) throw new InvalidOperationException("凭据照片尚未到达本机。请让保存该照片的设备上线，并在同步设置中重新交换数据。");
        var path = staged is null ? _photos.PathFor(Owner, attachment) : Path.Combine(FileSystem.CacheDirectory, attachment.Hash + ".jpg");
        var share = new Button { Text = "保存／分享凭据", FontSize = 14, MinimumHeightRequest = 44,
            BackgroundColor = Color.FromArgb("#EDF4F1"), TextColor = Color.FromArgb("#245B50") };
        share.Clicked += async (_, _) => await RunAsync(async () =>
        {
            CheckScope(); if (staged is not null) await File.WriteAllBytesAsync(path, staged); CheckScope();
            await Share.Default.RequestAsync(new ShareFileRequest { Title = "原始凭据", File = new ShareFile(path, attachment.ContentType) });
        });
        var page = new ContentPage { Title = "原始凭据" };
        var layout = new Grid { Padding = 12, RowDefinitions = { new RowDefinition(GridLength.Star), new RowDefinition(GridLength.Auto) } };
        layout.Add(new Image { Source = staged is null ? ImageSource.FromFile(path) : ImageSource.FromStream(() => new MemoryStream(staged, false)), Aspect = Aspect.AspectFit }); layout.Add(share, 0, 1);
        page.Content = layout; GuardPage(page, scope); await Navigation.PushAsync(page);
    }

    private async Task ImportAsync()
    {
        CheckScope(); var scope = _scope;
        var file = await FilePicker.Default.PickAsync(new PickOptions { PickerTitle = "选择微信、支付宝账单或已导出的流水（CSV / XLSX）" });
        if (file is null) return;
        if (!_customers.IsCurrent(scope)) return;
        await ResumeAfterPickerAsync(this);
        await using var stream = await file.OpenReadAsync();
        var rows = await LedgerImporter.ReadRowsAsync(stream, file.FileName);
        CheckScope(); await ImportOptionsAsync(rows);
    }
    private async Task PlatformAsync()
    {
        CheckScope(); var scope = _scope;
        _notice.Text = "正在读取本人已确认的平台消费…";
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var result = await PlatformLedgerReader.ReadAsync(_platform, timeout.Token);
        if (!_customers.IsCurrent(scope)) return;
        CheckScope(); await PreviewAsync(result);
    }

    private async Task PreviewAsync(LedgerImportResult result, bool requireReview = false, Func<Task<string>> afterSaved = null)
    {
        CheckScope(); var scope = _scope;
        var allRecords = await _store.SnapshotAsync(Owner); CheckScope();
        var ids = allRecords.Records.Select(x => x.Id).ToHashSet();
        static (DateTime, decimal, string, string) Signature(LedgerEntry entry) => (entry.OccurredAt.Date, entry.Amount, entry.Currency, entry.Direction);
        var signatures = _entries.Select(Signature).ToHashSet();
        int repeated = 0;
        var review = new List<ReviewRow>();
        foreach (var entry in result.Entries)
        {
            if (!ids.Add(entry.Id)) { repeated++; continue; }
            bool possible = !signatures.Add(Signature(entry));
            var item = new ReviewRow(entry, possible); if (requireReview) item.Selected = false;
            review.Add(item);
        }
        var notice = BusinessPageTypography.Body($"识别 {result.Entries.Count} 笔，重复 {repeated} 笔，跳过 {result.Skipped} 笔，待核对 {result.Errors.Count} 行。\n勾选要记入的流水；同日同金额的疑似重复项默认不选。平台消费与支付账单请只保留一份。");
        var page = new ContentPage { Title = "确认导入" };
        if (requireReview) notice.Text += "\n映射导入的候选均默认不选，请逐笔核对后勾选。";
        var list = new CollectionView { ItemsSource = review, SelectionMode = SelectionMode.None, ItemTemplate = new DataTemplate(() =>
        {
            var check = new CheckBox(); check.SetBinding(CheckBox.IsCheckedProperty, nameof(ReviewRow.Selected), mode: BindingMode.TwoWay);
            var label = BusinessPageTypography.Body(""); label.SetBinding(Label.TextProperty, nameof(ReviewRow.Text));
            var grid = new Grid { ColumnDefinitions = { new ColumnDefinition(GridLength.Auto), new ColumnDefinition(GridLength.Star) }, Padding = 8 };
            grid.Add(check); grid.Add(label, 1); return grid;
        }) };
        var confirm = new Button { Text = "记入勾选流水", FontSize = 14, MinimumHeightRequest = 44,
            BackgroundColor = Color.FromArgb("#176C5F"), TextColor = Colors.White };
        confirm.Clicked += async (_, _) =>
        {
            confirm.IsEnabled = false;
            try
            {
                if (!_customers.IsCurrent(scope)) throw new InvalidOperationException("账号或环境已切换，请取消本次导入。");
                CheckScope();
                int count = await _store.AddAsync(Owner, review.Where(x => x.Selected).Select(x => x.Entry));
                if (!_customers.IsCurrent(scope)) return;
                await Navigation.PopAsync(); await LoadAsync();
                _notice.Text = $"已记入 {count} 笔。跳过 {result.Skipped} 笔，待核对 {result.Errors.Count} 行。";
                if (count > 0 && afterSaved is not null) _notice.Text += "\n" + await afterSaved();
            }
            catch (Exception ex) { notice.Text = ex is InvalidOperationException or FormatException ? ex.Message : "导入失败，请重试。"; }
            finally { confirm.IsEnabled = true; }
        };
        var header = new VerticalStackLayout { Spacing = 8, Children = { notice } };
        if (result.Errors.Count > 0)
        {
            var errors = new Button { Text = "查看待核对行", FontSize = 14, MinimumHeightRequest = 44,
                BackgroundColor = Color.FromArgb("#EDF4F1"), TextColor = Color.FromArgb("#245B50") };
            errors.Clicked += async (_, _) =>
            {
                if (!_customers.IsCurrent(scope)) { notice.Text = "账号已切换，请关闭本页。"; return; }
                await page.DisplayAlertAsync("待核对（未导入）", string.Join("\n", result.Errors.Take(100)) + (result.Errors.Count > 100 ? "\n仅显示前 100 行，请分段导入核对。" : ""), "关闭");
            };
            header.Add(errors);
        }
        var layout = new Grid { Padding = 16, RowSpacing = 12, RowDefinitions =
        { new RowDefinition(GridLength.Auto), new RowDefinition(GridLength.Star), new RowDefinition(GridLength.Auto) } };
        layout.Add(header); layout.Add(list, 0, 1); layout.Add(confirm, 0, 2); page.Content = layout;
        GuardPage(page, scope);
        await Navigation.PushAsync(page);
    }

    private Task StatisticsAsync()
    {
        CheckScope();
        DateTime from, to;
        if (DateTime.TryParseExact(_month.Text?.Trim(), "yyyy-MM", CultureInfo.InvariantCulture, DateTimeStyles.None, out var month))
        { from = month; to = month.AddMonths(1).AddDays(-1); }
        else { from = _entries.Count > 0 ? _entries.Min(x => x.OccurredAt.Date) : DateTime.Today; to = _entries.Count > 0 ? _entries.Max(x => x.OccurredAt.Date) : DateTime.Today; }
        var page = new LedgerStatisticsPage(_customers, _store, from, to, () => _privacy.Check());
        GuardPage(page, _scope); return Navigation.PushAsync(page);
    }

    private async Task SyncSettingsAsync()
    {
        CheckScope(); var scope = _scope;
        var saved = await _sync.PairingKeyAsync(); CheckScope();
        var page = new ContentPage { Title = "多端同步" };
        var code = new Entry { Placeholder = "输入另一台设备的 40 位同步口令", Text = saved, IsPassword = true, FontSize = 14, MaxLength = 60 };
        var status = BusinessPageTypography.Body(_sync.Status);
        void Update() => Dispatcher.Dispatch(() => { if (_customers.IsCurrent(scope)) status.Text = _sync.Status; });
        page.Appearing += (_, _) => _sync.Changed += Update;
        page.Disappearing += (_, _) => _sync.Changed -= Update;
        var buttons = new VerticalStackLayout { Spacing = 8 };
        buttons.Add(Action("生成新口令", () => { CheckScope(); code.Text = LedgerSyncCrypto.CreatePairingKey(); code.IsPassword = false; return Task.CompletedTask; }));
        buttons.Add(Action("显示／隐藏口令", () => { code.IsPassword = !code.IsPassword; return Task.CompletedTask; }));
        buttons.Add(Action("复制口令", async () => { CheckScope(); _ = LedgerSyncCrypto.Key(code.Text, scope.UserId); await Clipboard.Default.SetTextAsync(code.Text); status.Text = "口令已复制，请在本人另一台设备中粘贴。"; }));
        buttons.Add(Action("启用本设备同步", async () => { CheckScope(); await _sync.ConfigureAsync(code.Text); CheckScope(); status.Text = _sync.Status; }));
        buttons.Add(Action("重新交换数据", () => { CheckScope(); _sync.Refresh(); return Task.CompletedTask; }));
        buttons.Add(Action("停止本设备同步", async () => { CheckScope(); await _sync.StopAsync(); code.Text = ""; status.Text = _sync.Status; }));
        page.Content = new ScrollView { Content = new VerticalStackLayout { Padding = 16, Spacing = 14, Children =
        {
            BusinessPageTypography.Body("首台设备生成口令并启用；其他设备登录同一账号，输入同一口令后启用。打开小账本后，应用运行期间自动交换新增、修改和删除。"),
            BusinessPageTypography.Body("账本保存在客户端，平台仅转发和短时缓存密文，最多 1 小时后回收。超过此时间，需一台保存最新账本的设备再次上线。请保管同步口令并定期导出备份。"),
            code, buttons, status,
            BusinessPageTypography.Body("更换口令后，所有设备需改用新口令。停止同步只影响本设备；平台已有密文仍按 1 小时到期清理。平台重启会提前清空中转缓存。")
        } } };
        GuardPage(page, scope); await Navigation.PushAsync(page);
    }

    private async Task ResolveConflictsAsync()
    {
        CheckScope(); var scope = _scope;
        var conflicts = await _store.ConflictsAsync(Owner); CheckScope();
        var content = new VerticalStackLayout { Padding = 16, Spacing = 14 };
        content.Add(BusinessPageTypography.Body("以下版本在不同设备被分别修改，暂不计入合计。选择后，结果会同步到其他已配对设备。"));
        foreach (var conflict in conflicts)
        {
            content.Add(BusinessPageTypography.Section($"流水 {conflict.Id[..Math.Min(8, conflict.Id.Length)]}"));
            foreach (var version in conflict.Versions)
            {
                content.Add(BusinessPageTypography.Body(version.Entry?.Display ?? "此版本已删除这笔流水。"));
                content.Add(Action(version.Entry is null ? "确认删除此流水" : "保留此版本", async () =>
                {
                    CheckScope();
                    await _store.ResolveAsync(Owner, conflict, version); CheckScope();
                    await Navigation.PopAsync(); await LoadAsync(); _notice.Text = "已选择冲突版本，等待同步到其他设备。";
                }));
            }
        }
        if (conflicts.Length == 0) content.Add(BusinessPageTypography.Body("当前没有同步冲突。"));
        var page = new ContentPage { Title = "处理同步冲突", Content = new ScrollView { Content = content } };
        GuardPage(page, scope); await Navigation.PushAsync(page);
    }

    private void GuardPage(ContentPage page, CustomerContext.Scope scope)
    {
        BusinessPageTypography.ApplyPageTitle(page);
        void Changed() => Dispatcher.Dispatch(() =>
        {
            if (!_customers.IsCurrent(scope))
                page.Content = LedgerPageNavigation.Wrap(page, new Label { Text = "账号或环境已切换，请返回并重新打开小账本。", FontSize = 14, Margin = 16 });
        });
        page.Appearing += (_, _) => { _customers.Changed += Changed; Changed(); };
        page.Disappearing += (_, _) => _customers.Changed -= Changed;
        if (page is LedgerStatisticsPage statistics)
        {
            void Unlocked() => Dispatcher.Dispatch(async () =>
            { if (!_privacy.IsLocked && _customers.IsCurrent(scope)) await statistics.RefreshAsync(); });
            page.Appearing += (_, _) => _privacy.Changed += Unlocked;
            page.Disappearing += (_, _) => _privacy.Changed -= Unlocked;
        }
        LedgerPrivacyGate.Attach(page, _privacy);
    }

    private async Task ExportAsync()
    {
        CheckScope();
        if (_conflicts.Length > 0) throw new InvalidOperationException("请先处理同步冲突，再导出完整流水。");
        var path = Path.Combine(FileSystem.CacheDirectory, $"小账本-{DateTime.Now:yyyyMMdd-HHmmss}-{Guid.NewGuid():N}.csv");
        await File.WriteAllTextAsync(path, LedgerImporter.Export(_entries));
        CheckScope();
        await Share.Default.RequestAsync(new ShareFileRequest { Title = "导出小账本（包含全部流水）", File = new ShareFile(path, "text/csv") });
        _notice.Text = "已生成全部流水CSV，不含凭据图片和同步版本。完整备份请使用“加密备份与恢复”。";
    }

    private sealed class ReviewRow(LedgerEntry entry, bool possible) : ObservableObject
    {
        public LedgerEntry Entry { get; } = entry;
        private bool _selected = !possible;
        public bool Selected { get => _selected; set => SetProperty(ref _selected, value); }
        public string Text => (possible ? "疑似重复，请核对\n" : "") + Entry.Display;
    }
}
