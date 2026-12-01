using CommunityToolkit.Maui.Storage;
using eShop.ClientApp.Services.PersonalLedger;

namespace eShop.ClientApp.Views;

public sealed partial class PersonalLedgerPage
{
    // Native camera/file pickers may put the application in the background. Keep the selected result
    // pending behind the opaque lock rather than discarding it or bypassing the privacy password.
    private async Task ResumeAfterPickerAsync(ContentPage page)
    {
        if (!_customers.IsCurrent(_openedScope)) throw new InvalidOperationException("账号或环境已切换，请重新打开小账本。");
        if (!_privacy.IsLocked) { CheckScope(); return; }
        var resumed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        void Check()
        {
            if (!_customers.IsCurrent(_openedScope)) resumed.TrySetException(new InvalidOperationException("账号或环境已切换，已取消本次文件操作。"));
            else if (!_privacy.IsLocked) resumed.TrySetResult();
        }
        void Leaving(object sender, EventArgs args) => resumed.TrySetException(new InvalidOperationException("已离开当前页面，请重新选择文件。"));
        _privacy.Changed += Check; _customers.Changed += Check; page.Disappearing += Leaving;
        try { Check(); await resumed.Task; CheckScope(); }
        finally { _privacy.Changed -= Check; _customers.Changed -= Check; page.Disappearing -= Leaving; }
    }
    private Button ToolAction(string title, Func<Task> action, Label status) => Action(title, async () =>
    {
        try { await action(); }
        catch (Exception ex) { status.Text = ex is FormatException or InvalidOperationException ? ex.Message : "操作未完成，请稍后重试。"; }
    });
    private static FlexLayout CategoryButtons(Entry field, IEnumerable<string> names)
    {
        var choices = new FlexLayout { Wrap = Microsoft.Maui.Layouts.FlexWrap.Wrap };
        foreach (var name in names)
        {
            var button = new Button { Text = name, FontSize = 12, MinimumHeightRequest = 40, Padding = new Thickness(10, 6), Margin = new Thickness(0, 0, 6, 6),
                BackgroundColor = Color.FromArgb("#EDF4F1"), TextColor = Color.FromArgb("#245B50"), CornerRadius = 8 };
            button.Clicked += (_, _) => { if (field.IsEnabled) field.Text = name; };
            choices.Add(button);
        }
        return choices;
    }

    private Task RefundAsync(LedgerEntry original)
    {
        CheckScope();
        var remaining = LedgerRefunds.Remaining(original, _entries);
        if (remaining <= 0) throw new InvalidOperationException("这笔支出已全额退款，请核对已关联的退款流水。");
        return EditAsync(new LedgerEntry { Direction = "退款", RefundOf = original.Id, Amount = remaining, Currency = original.Currency,
            Category = original.Category, Counterparty = original.Counterparty, Note = "退款关联原支出", OccurredAt = DateTime.Now }, true);
    }

    private async Task SelectExpenseAsync(string exceptId, Action<LedgerEntry> selected)
    {
        CheckScope(); var scope = _scope;
        var page = new ContentPage { Title = "选择退款原支出" };
        var search = new Entry { Placeholder = "搜索商家、日期、金额或分类", FontSize = 14, MaxLength = 200 };
        var rows = new VerticalStackLayout { Spacing = 10 };
        int shown = 30;
        void Render()
        {
            rows.Clear();
            var text = search.Text?.Trim() ?? "";
            var matches = _entries.Where(x => x.Id != exceptId && x.Direction == "支出" && (text.Length == 0 || $"{x.OccurredAt:yyyy-MM-dd} {x.Counterparty} {x.Amount:0.00} {x.Category}".Contains(text, StringComparison.CurrentCultureIgnoreCase)))
                .OrderByDescending(x => x.OccurredAt).ToArray();
            foreach (var entry in matches.Take(shown))
            {
                var choose = Action($"{entry.OccurredAt:yyyy-MM-dd} · {entry.Counterparty}\n{entry.Currency} {entry.Amount:0.00} · 可退 {LedgerRefunds.Remaining(entry, _entries, exceptId):0.00}", async () =>
                { CheckScope(); selected(entry); await Navigation.PopAsync(); });
                choose.HorizontalOptions = LayoutOptions.Fill; rows.Add(choose);
            }
            if (matches.Length == 0) rows.Add(BusinessPageTypography.Body("没有匹配的原支出。请先录入或导入真实原支出，再关联退款。"));
            if (matches.Length > shown) rows.Add(Action("显示更多", () => { shown += 30; Render(); return Task.CompletedTask; }));
        }
        search.TextChanged += (_, _) => { shown = 30; Render(); }; Render();
        page.Content = new ScrollView { Content = new VerticalStackLayout { Padding = 16, Spacing = 14, Children =
        { BusinessPageTypography.Body("选择已经实际付款的原支出。跨来源记录请保留同一笔原支出，避免重复计算可退金额。"), search, rows } } };
        GuardPage(page, scope); await Navigation.PushAsync(page);
    }

    private async Task CategoriesAsync()
    {
        CheckScope(); var scope = _scope;
        var settings = await _categoryStore.ReadAsync(Owner); CheckScope();
        var favorites = settings.Favorites.ToList();
        var page = new ContentPage { Title = "快捷分类" };
        var input = new Entry { Placeholder = "输入常用分类，例如餐饮", MaxLength = 50, FontSize = 14 };
        var rows = new VerticalStackLayout { Spacing = 8 };
        var error = BusinessPageTypography.Body("");
        void Render()
        {
            rows.Clear();
            foreach (var name in favorites.ToArray())
            {
                var row = new Grid { ColumnSpacing = 8, ColumnDefinitions = { new ColumnDefinition(GridLength.Star), new ColumnDefinition(GridLength.Auto), new ColumnDefinition(GridLength.Auto) } };
                row.Add(BusinessPageTypography.Body(name));
                var up = Action("上移", () => { CheckScope(); int index = favorites.IndexOf(name); if (index > 0) (favorites[index - 1], favorites[index]) = (favorites[index], favorites[index - 1]); Render(); return Task.CompletedTask; });
                up.IsEnabled = favorites.IndexOf(name) > 0;
                row.Add(up, 1); row.Add(Action("移出快捷", () => { CheckScope(); favorites.Remove(name); Render(); return Task.CompletedTask; }), 2); rows.Add(row);
            }
        }
        var add = ToolAction("添加快捷分类", () =>
        {
            CheckScope(); var name = input.Text?.Trim() ?? "";
            var next = new LedgerCategorySettings(favorites.Append(name).ToArray()); next.Validate();
            favorites.Add(name); input.Text = ""; Render(); return Task.CompletedTask;
        }, error);
        var save = ToolAction("保存快捷分类", async () =>
        { CheckScope(); var next = new LedgerCategorySettings(favorites.ToArray()); await _categoryStore.SaveAsync(Owner, next); CheckScope(); _categories = next; await Navigation.PopAsync(); _notice.Text = "快捷分类已保存；已有流水分类不变。"; }, error);
        var reset = Action("填入默认分类", () => { CheckScope(); favorites = LedgerCategorySettings.Default.Favorites.ToList(); Render(); return Task.CompletedTask; });
        Render();
        var layout = new Grid { Padding = 16, RowSpacing = 10, RowDefinitions = { new RowDefinition(GridLength.Star), new RowDefinition(GridLength.Auto) } };
        layout.Add(new ScrollView { Content = new VerticalStackLayout { Spacing = 12, Children =
        { BusinessPageTypography.Body("自定义并排序本机常用分类，最多40项。记账页优先显示前12项，也会补充最近使用的分类；输入框仍可自由填写。移出快捷不会修改或删除已有流水。"), input, add, error, rows, reset } } });
        save.BackgroundColor = Color.FromArgb("#176C5F"); save.TextColor = Colors.White;
        layout.Add(save, 0, 1); page.Content = layout;
        GuardPage(page, scope); await Navigation.PushAsync(page);
    }

    private async Task BackupAsync()
    {
        CheckScope(); var scope = _scope;
        var page = new ContentPage { Title = "加密备份与恢复" };
        var password = new Entry { Placeholder = "备份密码（10至128个字符）", IsPassword = true, MaxLength = 128, FontSize = 14 };
        var confirm = new Entry { Placeholder = "创建备份时，再输入一次密码", IsPassword = true, MaxLength = 128, FontSize = 14 };
        var status = BusinessPageTypography.Body("");
        var buttons = new VerticalStackLayout { Spacing = 8 };
        var previewRows = new VerticalStackLayout { Spacing = 10, IsVisible = false };
        LedgerBackupPreview pending = null;
        async Task Work(Func<Task> action)
        {
            buttons.IsEnabled = false; previewRows.IsEnabled = false;
            try { CheckScope(); await action(); }
            catch (Exception ex) { status.Text = ex is FormatException or InvalidOperationException ? ex.Message : "备份操作未完成，请检查文件、安全存储或可用空间后重试。"; }
            finally { buttons.IsEnabled = true; previewRows.IsEnabled = true; password.Text = ""; confirm.Text = ""; }
        }
        buttons.Add(Action("创建并保存完整加密备份", () => Work(async () =>
        {
            pending = null; previewRows.IsVisible = false;
            if (password.Text != confirm.Text) throw new FormatException("两次备份密码不一致。");
            string secret = password.Text; status.Text = "正在打包并加密流水、凭据和同步版本…";
            var categories = await _categoryStore.ReadAsync(Owner); CheckScope();
            var encrypted = await Task.Run(() => LedgerBackup.CreateAsync(Owner, secret, _store, _photos, categories)); CheckScope();
            using var data = new MemoryStream(encrypted, false);
            var result = await FileSaver.Default.SaveAsync($"小账本-{DateTime.Now:yyyyMMdd-HHmmss}.eshlb", data, CancellationToken.None);
            status.Text = result.IsSuccessful ? "完整加密备份已保存。密码无法找回，请单独妥善保管并定期验证恢复。" : "未保存备份，请重新创建并选择保存位置。";
        })));
        buttons.Add(Action("选择加密备份并预览", () => Work(async () =>
        {
            pending = null; previewRows.IsVisible = false;
            var file = await FilePicker.Default.PickAsync(new PickOptions { PickerTitle = "选择完整加密备份（.eshlb）" });
            if (file is null) return; await ResumeAfterPickerAsync(page);
            await using var stream = await file.OpenReadAsync(); using var data = new MemoryStream(); var buffer = new byte[81920]; int count;
            while ((count = await stream.ReadAsync(buffer)) > 0)
            { if (data.Length + count > LedgerBackup.MaxBytes) throw new FormatException("备份文件超过128 MiB上限。"); await data.WriteAsync(buffer.AsMemory(0, count)); }
            string secret = password.Text; status.Text = "正在解密并校验完整性…";
            pending = await Task.Run(() => LedgerBackup.Open(Owner, secret, data.ToArray())); CheckScope();
            previewRows.IsVisible = true;
            status.Text = $"备份时间：{pending.Manifest.CreatedUtc.ToLocalTime():yyyy-MM-dd HH:mm}\n有效流水 {pending.Entries} 笔，删除标记 {pending.Deleted} 笔，冲突 {pending.Conflicts} 笔，凭据 {pending.Photos.Length} 张，快捷分类 {pending.Manifest.Categories.Favorites.Length} 项。\n预览完成，尚未修改本机账本。";
        })));
        var restoreCategories = new CheckBox { IsChecked = true };
        var options = new Grid { ColumnSpacing = 6, ColumnDefinitions = { new ColumnDefinition(GridLength.Auto), new ColumnDefinition(GridLength.Star) } };
        options.Add(restoreCategories); options.Add(BusinessPageTypography.Body("恢复备份中的快捷分类（替换本机设置）"), 1);
        previewRows.Add(options);
        previewRows.Add(Action("确认合并恢复", () => Work(async () =>
        {
            var backup = pending ?? throw new InvalidOperationException("请先选择备份并核对预览。");
            var result = await LedgerBackup.RestoreAsync(Owner, backup, _store, _photos); CheckScope();
            if (restoreCategories.IsChecked) { await _categoryStore.SaveAsync(Owner, backup.Manifest.Categories); _categories = backup.Manifest.Categories; }
            pending = null; previewRows.IsVisible = false;
            status.Text = $"已合并恢复，更新 {result.Changed} 笔，当前冲突 {result.Conflicts} 笔。旧备份不会覆盖较新修改或恢复已删除记录；请返回核对。";
        })));
        page.Content = new ScrollView { Content = new VerticalStackLayout { Padding = 16, Spacing = 14, Children =
        { BusinessPageTypography.Section("完整备份 · 密码独立保管"),
            BusinessPageTypography.Body("包含流水、退款关联、全部被引用的凭据、删除标记、冲突版本和快捷分类。AES-GCM加密，平台不代存。单文件最多128 MiB，凭据合计最多96 MiB；缺图或超限时停止，不生成残缺备份。"),
            BusinessPageTypography.Body("只能在同一账号和后端环境恢复，采用合并方式保留较新的修改和删除。同步口令、本机隐私密码不放入备份；恢复不会解除本机隐私锁。"),
            password, confirm, buttons, status, previewRows } } };
        page.Disappearing += (_, _) => { password.Text = ""; confirm.Text = ""; };
        GuardPage(page, scope); await Navigation.PushAsync(page);
    }

    private async Task PrivacySettingsAsync()
    {
        CheckScope(); var scope = _scope;
        var page = new ContentPage { Title = "小账本隐私锁" };
        var current = new Entry { Placeholder = "当前隐私密码（首次设置留空）", IsPassword = true, MaxLength = 128, FontSize = 14 };
        var password = new Entry { Placeholder = "新隐私密码（6至128个字符）", IsPassword = true, MaxLength = 128, FontSize = 14 };
        var confirm = new Entry { Placeholder = "再次输入新密码", IsPassword = true, MaxLength = 128, FontSize = 14 };
        var status = BusinessPageTypography.Body(_privacy.Enabled ? "本机隐私锁已启用。" : "本机隐私锁未启用。");
        async Task Configure(bool disable)
        {
            CheckScope();
            if (!disable && (string.IsNullOrEmpty(password.Text) || password.Text != confirm.Text)) throw new FormatException("请填写新密码并确认两次输入一致。");
            try { await _privacy.ConfigureAsync(current.Text, disable ? "" : password.Text); status.Text = disable ? "本机隐私锁已关闭。" : "本机隐私密码已保存。请妥善保管，密码无法找回。"; }
            finally { current.Text = ""; password.Text = ""; confirm.Text = ""; }
        }
        var choices = new VerticalStackLayout { Spacing = 8, Children =
        {
            ToolAction("设置／更改隐私密码", () => Configure(false), status), ToolAction("关闭隐私锁", () => Configure(true), status),
            ToolAction("立即锁定", () => { CheckScope(); if (!_privacy.Enabled) throw new InvalidOperationException("请先设置隐私密码。"); _privacy.Lock(); return Task.CompletedTask; }, status)
        } };
        page.Content = new ScrollView { Content = new VerticalStackLayout { Padding = 16, Spacing = 14, Children =
        { BusinessPageTypography.Body("锁定后隐藏所有账本页面和凭据；应用进入后台／休眠时自动锁定。重新打开账本也需解锁，进入其他账本子页可沿用当前解锁状态。连续输错会暂时限制尝试。"),
            BusinessPageTypography.Body("仅保护本机界面访问，不能代替设备锁或磁盘加密。本机流水和凭据仍由应用数据目录保存；导出的CSV、Excel、PDF和分享的图片没有此锁。隐私密码不上传平台、不进入备份，忘记后无法找回。"),
            status, current, password, confirm, choices } } };
        page.Disappearing += (_, _) => { current.Text = ""; password.Text = ""; confirm.Text = ""; };
        GuardPage(page, scope); await Navigation.PushAsync(page);
    }
}
