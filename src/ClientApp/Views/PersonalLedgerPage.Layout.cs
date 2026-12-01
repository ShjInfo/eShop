using eShop.ClientApp.Services.PersonalLedger;

namespace eShop.ClientApp.Views;

public sealed partial class PersonalLedgerPage
{
    private readonly Label _listCaption = BusinessPageTypography.Body("流水");
    private readonly Label _validationNotice = new() { FontSize = 14, TextColor = Color.FromArgb("#9B3636"), IsVisible = false };
    private readonly Grid _commandLayer = new() { IsVisible = false, ZIndex = 100 };
    private readonly List<Button> _commandToggles = [];
    private Grid _dataArea;
    private readonly VerticalStackLayout _listAlerts = new() { Spacing = 6 };
    private readonly Label _pageStatus = new() { FontSize = 12, TextColor = Colors.Gray, Padding = 12, HorizontalTextAlignment = TextAlignment.Center };
    private CollectionView _rowList;
    private bool _loadingRows;

    private string EntryCategory(LedgerEntry entry) => entry.Direction == "退款" ? _originalCategories.GetValueOrDefault(entry.RefundOf, entry.Category) : entry.Category;
    private void ResetLoadedRows()
    {
        if (_rowList is not null) _rowList.RemainingItemsThreshold = -1;
        _pages.Reset([]); _rows.Clear(); _listAlerts.Clear(); _pageStatus.Text = "";
    }
    private void LoadNextRows()
    {
        if (_loadingRows || _privacy.IsLocked || _scope is null || !_customers.IsCurrent(_scope)) return;
        _loadingRows = true;
        try
        {
            foreach (var entry in _pages.Next()) _rows.Add(entry);
            _pageStatus.IsVisible = _pages.TotalCount > 30;
            _pageStatus.Text = _pages.HasMore ? $"已显示 {_pages.LoadedCount} / {_pages.TotalCount} 笔 · 下滑自动加载" : $"已显示全部 {_pages.TotalCount} 笔";
            if (_rowList is not null) _rowList.RemainingItemsThreshold = _pages.HasMore ? 5 : -1;
        }
        finally { _loadingRows = false; }
    }

    protected override bool OnBackButtonPressed()
    {
        if (_commandLayer.IsVisible) { SetCommandMenuVisible(false); return true; }
        return TaskPageNavigation.HandleSystemBack(this) || base.OnBackButtonPressed();
    }

    private View CreateCommandMenuButton()
    {
        var button = new Button { Text = "⋮", FontSize = 24, WidthRequest = 40, MinimumHeightRequest = 44,
            Padding = 0, BackgroundColor = Colors.Transparent, TextColor = Color.FromArgb("#245B50"), AutomationId = "LedgerCommands" };
        SemanticProperties.SetDescription(button, "展开账本操作菜单"); ToolTipProperties.SetText(button, "账本操作");
        button.Clicked += (_, _) => { if (!_busy && !_privacy.IsLocked) SetCommandMenuVisible(!_commandLayer.IsVisible); };
        _commandToggles.Add(button); UpdateCommandAvailability(); return button;
    }

    private void UpdateCommandAvailability()
    {
        foreach (var button in _commandToggles) button.IsEnabled = !_busy && !_privacy.IsLocked;
    }

    private void SetCommandMenuVisible(bool visible)
    {
        _commandLayer.IsVisible = visible;
        if (_dataArea is not null) _dataArea.IsEnabled = !visible;
        foreach (var button in _commandToggles)
        {
            button.Text = visible ? "×" : "⋮";
            SemanticProperties.SetDescription(button, visible ? "收起账本操作菜单" : "展开账本操作菜单");
        }
        if (visible) { _month.Unfocus(); _search.Unfocus(); }
    }

    // Named commands keep layout groups and automation identities independent of insertion order.
    private sealed record LedgerCommands(Button Manual, Button Import, Button Sms, Button Platform,
        Button Export, Button Sync, Button WebCalendar, Button Statistics, Button Ai, Button Help);

    private void BuildHomeLayout(LedgerCommands commands)
    {
        var filters = new VerticalStackLayout { Spacing = 6, Padding = new Thickness(0, 4, 0, 8), IsVisible = false, AutomationId = "LedgerFilters", Children =
        {
            new HorizontalStackLayout { Spacing = 8, Children = { _month, Action("全部月份", () => { _month.Text = ""; return Task.CompletedTask; }) } }, _search
        }};
        var totals = new Border { Padding = 10, Margin = new Thickness(0, 0, 0, 8), BackgroundColor = Color.FromArgb("#F0F7F5"), Content = _summary,
            IsVisible = false, AutomationId = "LedgerSummary" };
        Button Toggle(string title, string id, View target)
        {
            var button = new Button { Text = title + " ▾", AutomationId = id, FontSize = 12, MinimumHeightRequest = 40,
                Padding = new Thickness(8, 4), BackgroundColor = Colors.Transparent, TextColor = Color.FromArgb("#245B50") };
            button.Clicked += (_, _) => { target.IsVisible = !target.IsVisible; button.Text = title + (target.IsVisible ? " ▴" : " ▾"); };
            return button;
        }
        _listCaption.FontSize = 13; _listCaption.VerticalOptions = LayoutOptions.Center; _listCaption.LineBreakMode = LineBreakMode.TailTruncation;
        var toolbar = new Grid { ColumnSpacing = 4, ColumnDefinitions = { new(GridLength.Star), new(GridLength.Auto), new(GridLength.Auto) } };
        toolbar.Add(_listCaption); toolbar.Add(Toggle("筛选", "LedgerFilterToggle", filters), 1); toolbar.Add(Toggle("汇总", "LedgerSummaryToggle", totals), 2);
        var notices = new VerticalStackLayout { Spacing = 6, Children = { _notice, _validationNotice, _listAlerts } };
        var headings = RowGrid(); headings.Padding = new Thickness(8, 4);
        headings.Add(Caption("时间")); headings.Add(Caption("交易 / 分类"), 1);
        var amountHeading = Caption("金额"); amountHeading.HorizontalTextAlignment = TextAlignment.End; headings.Add(amountHeading, 2);
        _rowList = new CollectionView { ItemsSource = _rows, SelectionMode = SelectionMode.None, AutomationId = "LedgerRows",
            ItemsUpdatingScrollMode = ItemsUpdatingScrollMode.KeepScrollOffset, Footer = _pageStatus,
            EmptyView = BusinessPageTypography.Body("还没有流水，可从右上角操作菜单记账或导入。"),
            ItemTemplate = new DataTemplate(() =>
            {
                var cell = new ContentView();
                cell.BindingContextChanged += (_, _) => cell.Content = cell.BindingContext is LedgerEntry entry ? CreateLedgerRow(entry, EntryCategory(entry)) : null;
                return cell;
            }) };
        _rowList.RemainingItemsThresholdReached += (_, _) => LoadNextRows();
        _dataArea = new Grid { Padding = new Thickness(12, 0, 12, 8), RowSpacing = 0, RowDefinitions =
        { new(GridLength.Auto), new(GridLength.Auto), new(GridLength.Auto), new(GridLength.Auto), new(GridLength.Auto), new(GridLength.Star) } };
        _dataArea.Add(toolbar); _dataArea.Add(filters, 0, 1); _dataArea.Add(totals, 0, 2);
        _dataArea.Add(notices, 0, 3); _dataArea.Add(headings, 0, 4); _dataArea.Add(_rowList, 0, 5);
        _surface.Add(_dataArea);

        var backdrop = new BoxView { Color = Color.FromArgb("#50000000") };
        var dismiss = new TapGestureRecognizer(); dismiss.Tapped += (_, _) => SetCommandMenuVisible(false); backdrop.GestureRecognizers.Add(dismiss);
        _commandLayer.Add(backdrop);
        var close = new Button { Text = "×", FontSize = 22, WidthRequest = 40, MinimumHeightRequest = 40, Padding = 0,
            BackgroundColor = Colors.Transparent, TextColor = Color.FromArgb("#245B50"), AutomationId = "LedgerCommandsClose" };
        SemanticProperties.SetDescription(close, "关闭账本操作菜单"); close.Clicked += (_, _) => SetCommandMenuVisible(false);
        var menuTitle = new Grid { ColumnDefinitions = { new(GridLength.Star), new(GridLength.Auto) } };
        var menuHeading = BusinessPageTypography.Title("账本操作"); menuHeading.VerticalOptions = LayoutOptions.Center;
        menuTitle.Add(menuHeading); menuTitle.Add(close, 1); _actions.Add(menuTitle);
        void Group(string title, params Button[] buttons)
        {
            _actions.Add(BusinessPageTypography.Section(title));
            var group = new Grid { ColumnSpacing = 8, RowSpacing = 6, ColumnDefinitions = { new(GridLength.Star), new(GridLength.Star) } };
            for (int i = 0; i < buttons.Length; i++)
            {
                var button = buttons[i]; button.Margin = 0; button.WidthRequest = -1; button.FontSize = 14; button.Padding = new Thickness(8, 8);
                button.HorizontalOptions = LayoutOptions.Fill; button.MinimumHeightRequest = 44;
                button.Clicked += (_, _) => SetCommandMenuVisible(false);
                if (i % 2 == 0) group.RowDefinitions.Add(new(GridLength.Auto)); group.Add(button, i % 2, i / 2);
            }
            _actions.Add(group);
        }
        commands.Manual.BackgroundColor = Color.FromArgb("#176C5F"); commands.Manual.TextColor = Colors.White;
        commands.Ai.Text = "AI 操作指导";
        foreach (var (button, id) in new[] {
            (commands.Manual, "LedgerManualEntry"), (commands.Import, "LedgerImport"),
            (commands.Sms, "LedgerSms"), (commands.Platform, "LedgerPlatform"),
            (commands.Export, "LedgerExportAll"), (commands.Sync, "LedgerSync"),
            (commands.WebCalendar, "LedgerWebCalendar"), (commands.Statistics, "LedgerStatistics"),
            (commands.Ai, "PersonalLedgerAi"), (commands.Help, "LedgerHelp") })
            if (string.IsNullOrEmpty(button.AutomationId)) button.AutomationId = id;
        Group("记账", commands.Manual, commands.Import, commands.Sms, commands.Platform);
        Group("统计与导出", commands.Statistics, commands.Export);
        Group("同步与安全", commands.Sync, commands.WebCalendar, Action("加密备份与恢复", BackupAsync), Action("隐私锁", PrivacySettingsAsync),
            Action("立即锁定", () => { if (!_privacy.Enabled) throw new InvalidOperationException("请先在隐私锁中设置本机密码。"); _privacy.Lock(); return Task.CompletedTask; }));
        Group("偏好与帮助", Action("快捷分类", CategoriesAsync), commands.Ai, commands.Help);
        _actions.Add(_syncStatus); _actions.Padding = 16; _actions.Spacing = 12;
        var panel = new Border { BackgroundColor = Colors.White, Stroke = Color.FromArgb("#DCE8E3"), StrokeThickness = 1,
            HorizontalOptions = LayoutOptions.End, WidthRequest = 340, Content = new ScrollView { Content = _actions }, AutomationId = "LedgerCommandPanel" };
        _commandLayer.Add(panel); _surface.Add(_commandLayer);
        SizeChanged += (_, _) => { if (Width > 0) panel.WidthRequest = Math.Min(360, Math.Max(0, Width - 24)); };
        Content = _surface;
    }

    private static Label Caption(string text) => new() { Text = text, FontSize = 12, TextColor = Color.FromArgb("#66756F"), LineBreakMode = LineBreakMode.TailTruncation, MaxLines = 1 };
    private static Grid RowGrid() => new() { ColumnSpacing = 8,
        ColumnDefinitions = { new(new GridLength(64)), new(GridLength.Star), new(GridLength.Auto), new(new GridLength(32)) } };

    private View CreateLedgerRow(LedgerEntry entry, string category)
    {
        var row = RowGrid(); row.Padding = new Thickness(8, 10);
        row.Add(new VerticalStackLayout { Spacing = 3, VerticalOptions = LayoutOptions.Center, Children =
        { Caption(entry.OccurredAt.ToString(string.IsNullOrWhiteSpace(_month.Text) ? "yyyy-MM-dd" : "MM-dd")), Caption(entry.OccurredAt.ToString("HH:mm")) } });
        var party = BusinessPageTypography.Body(string.IsNullOrWhiteSpace(entry.Counterparty) ? category : entry.Counterparty);
        party.LineBreakMode = LineBreakMode.TailTruncation; party.MaxLines = 1;
        var detail = new VerticalStackLayout { Spacing = 3, VerticalOptions = LayoutOptions.Center, Children =
        { party, Caption(category + " · " + entry.Source + (entry.Attachments.Length > 0 ? $" · 凭据 {entry.Attachments.Length}" : "")) } };
        if (!string.IsNullOrWhiteSpace(entry.Note)) detail.Add(Caption(entry.Note));
        if (entry.Direction == "支出" && LedgerRefunds.Remaining(entry, _entries) is var remaining && remaining < entry.Amount)
            detail.Add(Caption($"已退 {entry.Amount - remaining:0.00} · 可退 {remaining:0.00}"));
        else if (entry.Direction == "退款" && !string.IsNullOrWhiteSpace(entry.RefundOf)) detail.Add(Caption("已关联原支出"));
        row.Add(detail, 1);
        var value = BusinessPageTypography.Body(entry.Amount.ToString("0.00")); value.FontAttributes = FontAttributes.Bold;
        value.HorizontalTextAlignment = TextAlignment.End;
        value.TextColor = entry.Direction is "收入" or "退款" ? Color.FromArgb("#176C5F") : Color.FromArgb("#19332C");
        var kind = Caption(entry.Currency + " · " + entry.Direction); kind.HorizontalTextAlignment = TextAlignment.End;
        row.Add(new VerticalStackLayout { Spacing = 3, VerticalOptions = LayoutOptions.Center, Children = { value, kind } }, 2);
        var more = Action("⋯", () => ShowEntryActionsAsync(entry, category));
        more.AutomationId = "LedgerEntryActions"; more.BackgroundColor = Colors.Transparent; more.Margin = 0; more.Padding = 0;
        more.WidthRequest = 32; more.MinimumWidthRequest = 32; more.MinimumHeightRequest = 44; more.FontSize = 22; more.VerticalOptions = LayoutOptions.Center;
        SemanticProperties.SetDescription(more, "查看和操作这笔流水"); ToolTipProperties.SetText(more, "流水操作"); row.Add(more, 3);
        return new VerticalStackLayout { Spacing = 0, Children = { row, new BoxView { HeightRequest = 1, Color = Color.FromArgb("#E5ECE8") } } };
    }

    private async Task ShowEntryActionsAsync(LedgerEntry entry, string category)
    {
        CheckScope();
        var options = new List<string> { "查看详情", "编辑" };
        if (entry.Direction == "支出" && LedgerRefunds.Remaining(entry, _entries) > 0) options.Add("记退款");
        if (entry.Attachments.Length > 0) options.Add("查看凭据"); options.Add("删除");
        string choice = await DisplayActionSheetAsync("流水操作", "取消", null, options.ToArray()); CheckScope();
        switch (choice)
        {
            case "查看详情":
                string details = (entry with { Category = category }).Display;
                if (entry.Direction == "支出") { var remaining = LedgerRefunds.Remaining(entry, _entries); details += $"\n已退 {entry.Amount - remaining:0.00} · 可退 {remaining:0.00}"; }
                var detailsPage = new ContentPage { Title = "流水详情", Content = new ScrollView
                { Content = new VerticalStackLayout { Padding = 16, Children = { BusinessPageTypography.Body(details) } } } };
                GuardPage(detailsPage, _scope); await Navigation.PushAsync(detailsPage); break;
            case "编辑": await EditAsync(entry); break;
            case "记退款": await RefundAsync(entry); break;
            case "查看凭据":
                if (entry.Attachments.Length == 1) await ViewPhotoAsync(entry.Attachments[0]);
                else
                {
                    var choices = new VerticalStackLayout { Padding = 16, Spacing = 8 };
                    foreach (var photo in entry.Attachments) choices.Add(Action(photo.Name, () => ViewPhotoAsync(photo)));
                    var photosPage = new ContentPage { Title = "选择原始凭据", Content = new ScrollView { Content = choices } };
                    GuardPage(photosPage, _scope); await Navigation.PushAsync(photosPage);
                }
                break;
            case "删除":
                var observed = await _store.RevisionsAsync(Owner, entry.Id);
                if (observed.Any(x => x.Entry != entry)) throw new InvalidOperationException("流水已更新，请刷新后再删除。");
                if (!await DisplayAlertAsync("删除流水", $"删除这笔 {entry.Direction} {entry.Currency} {entry.Amount:0.00}？原订单不受影响。", "删除", "取消")) return;
                CheckScope(); await _store.SaveObservedAsync(Owner, entry.Id, null, observed); CheckScope();
                await LoadAsync(); _notice.Text = "流水已删除。"; break;
        }
    }
}
