#if WINDOWS || ANDROID
using eShop.Chat;
using Microsoft.Extensions.DependencyInjection;

namespace eShop.ClientApp.Views;

internal sealed partial class ShopChatWorkspace
{
    private readonly Grid _messageWorkspace = new() { ColumnDefinitions = [new(278), new(GridLength.Star)] };
    private readonly VerticalStackLayout _directoryItems = new() { Spacing = 4 };
    private readonly SearchBar _directorySearch = new() { Placeholder = "搜索联系人", MaxLength = 80, FontSize = 13 };
    private readonly Label _directoryStatus = new() { FontSize = 12, IsVisible = false };
    private readonly ScrollView _messageDetail = new();
    private readonly ContentView _rightPane = new();
    private PrivateContactView _privateChat;
    private ContractWitnessView _witnessPane;
    private NotificationsContentView _letterPane;
    private Task _letterShutdown = Task.CompletedTask;
    private int _paneRequest;
    private View _directoryPane;
    private Button _directoryToggle;
    private bool _directoryIsOverlay;
    private MessageDirectoryEntry[] _directoryRows = [];
#if WINDOWS
    // Account-scoped workspace memory only. Encrypted history remains in the existing device store.
    private readonly Dictionary<Guid, (string Preview, DateTime Time)> _localPreviews = [];
#endif
    private MessageDirectoryEntry _selectedMessage;
    private bool _showingShopChats;
    private bool _refreshingDirectory;
    private ContactEntry[] _contactRequests=[];
    private bool _requestsOpen;
    private readonly Dictionary<Guid,bool> _deviceVerification=[];

    private View CreateWindowsWorkspace()
    {
        _directoryToggle = WorkspaceButton("折叠通讯录");
        _directoryToggle.Text = "☰";
        _directoryToggle.WidthRequest = 36;
        _directoryToggle.Padding = 0;
        _directoryToggle.Clicked += (_, _) => SetDirectoryVisible(!_directoryPane.IsVisible);
        var header = new Grid
        {
            Padding = new(14, 8), ColumnSpacing = 10,
            ColumnDefinitions = [new(GridLength.Auto), new(GridLength.Star), new(GridLength.Auto)]
        };
        header.Add(_directoryToggle);
        header.Add(new Label { Text = "站内私信", FontSize = 16, FontAttributes = FontAttributes.Bold, VerticalTextAlignment = TextAlignment.Center }, 1);
        if (_closeWorkspace is not null) header.Add(Action("关闭", _closeWorkspace), 2);

        var directory = new Grid
        {
            Padding = new(12), RowSpacing = 6,
            RowDefinitions = [new(GridLength.Auto), new(GridLength.Auto), new(GridLength.Auto), new(GridLength.Auto), new(GridLength.Star)]
        };
        header.Padding = new(12, 4);
        directory.RowDefinitions.RemoveAt(2);
        var directoryHeading = new Grid { ColumnDefinitions = [new(GridLength.Star), new(GridLength.Auto), new(GridLength.Auto)] };
        directoryHeading.Add(new Label { Text = "通讯录", FontSize = 14, FontAttributes = FontAttributes.Bold, VerticalOptions = LayoutOptions.Center });
        var addContact = Action("＋", OpenDirectoryManagerAsync);
        ToolTipProperties.SetText(addContact, "添加联系人");
        SemanticProperties.SetDescription(addContact, "添加联系人");
        var directoryMenu = Action("⋯", OpenDirectoryMenuAsync);
        ToolTipProperties.SetText(directoryMenu, "通讯录更多操作");
        SemanticProperties.SetDescription(directoryMenu, "通讯录更多操作");
        directoryHeading.Add(addContact, 1);
        directoryHeading.Add(directoryMenu, 2);
        directory.Add(directoryHeading);
        directory.Add(_directorySearch, 0, 1);
        directory.Add(_directoryStatus, 0, 2);
        directory.Add(new ScrollView { Content = _directoryItems }, 0, 3);
        _directorySearch.TextChanged += (_, _) => RenderDirectory();

        var pane = new Border { Content = directory, Stroke = Color.FromArgb("#DCE6E0"), StrokeThickness = 1 };
        pane.SetAppThemeColor(BackgroundColorProperty, Color.FromArgb("#F6F9F7"), Color.FromArgb("#202C26"));
        _directoryPane = pane;
        _messageWorkspace.Add(pane);
        _rightPane.Content = _messageDetail;
        _messageWorkspace.Add(_rightPane, 1);
        _messageWorkspace.SizeChanged += (_, _) => ResizeDirectory();

        var page = new Grid { RowDefinitions = [new(GridLength.Auto), new(GridLength.Star)] };
        page.Add(header);
        page.Add(_messageWorkspace, 0, 1);
        RenderDetail();
        return page;
    }

    private void ResizeDirectory()
    {
        var width = _messageWorkspace.Width;
        if (width <= 0) return;
        var overlay = width < 600;
        if (overlay != _directoryIsOverlay)
        {
            _directoryIsOverlay = overlay;
            _directoryPane.IsVisible = !overlay || _selectedMessage is null;
        }
        Grid.SetColumnSpan(_directoryPane, overlay ? 2 : 1);
        _directoryPane.ZIndex = overlay ? 2 : 0;
        _directoryPane.HorizontalOptions = overlay ? LayoutOptions.Start : LayoutOptions.Fill;
        _directoryPane.WidthRequest = overlay ? Math.Min(278, width * .85) : -1;
        _messageWorkspace.ColumnDefinitions[0].Width = new(_directoryPane.IsVisible && !overlay
            ? Math.Clamp(width * 0.34, 170, 278)
            : 0);
        _directoryToggle.Text = _directoryPane.IsVisible ? "折叠通讯录" : "展开通讯录";
        var toggleHint = _directoryToggle.Text;
        _directoryToggle.Text = "☰";
        ToolTipProperties.SetText(_directoryToggle, toggleHint);
        SemanticProperties.SetDescription(_directoryToggle, toggleHint);
    }

    private void SetDirectoryVisible(bool visible)
    {
        _directoryPane.IsVisible = visible;
        ResizeDirectory();
    }

    private static Button WorkspaceButton(string title, bool primary = false)
    {
        var button = new Button
        {
            Text = title, FontSize = 13, MinimumHeightRequest = 36, CornerRadius = 6,
            BorderWidth = 1, Padding = new(12, 4), Margin = new(0, 0, 6, 4)
        };
        button.SetAppThemeColor(Button.BackgroundColorProperty, Color.FromArgb(primary ? "#15563C" : "#FFFFFF"),
            Color.FromArgb(primary ? "#91D3AB" : "#293A32"));
        button.SetAppThemeColor(Button.TextColorProperty, primary ? Colors.White : Color.FromArgb("#204737"),
            Color.FromArgb(primary ? "#133725" : "#E3F3EA"));
        button.SetAppThemeColor(Button.BorderColorProperty, Color.FromArgb(primary ? "#15563C" : "#CCDCD3"),
            Color.FromArgb(primary ? "#91D3AB" : "#567264"));
        return button;
    }

    private static Button Action(string title, Func<Task> action, bool primary = false)
    {
        var button = WorkspaceButton(title, primary);
        button.Clicked += async (_, _) => await action();
        return button;
    }

    private async Task WatchDirectoryAsync(CancellationToken token)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(12));
        try
        {
            do { await RefreshDirectoryAsync(); }
            while (await timer.WaitForNextTickAsync(token));
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
    }

    private async Task RefreshDirectoryAsync()
    {
        if (_refreshingDirectory || lifetime is null || lifetime.IsCancellationRequested || !customers.IsCurrent(scope)) return;
        if (!scope.IsAuthenticated)
        {
            _directoryStatus.Text = "请先登录，再查看站内私信。";
            _directoryStatus.IsVisible = true;
            return;
        }

        var token = lifetime.Token;
        _refreshingDirectory = true;
        if (_directoryRows.Length == 0)
        {
            _directoryStatus.Text = "正在加载通讯录…";
            _directoryStatus.IsVisible = true;
        }
        try
        {
            var directoryTask=service.RefreshMessageDirectoryAsync(token);
            var requestsTask=service.ContactsAsync(token);
            await Task.WhenAll(directoryTask,requestsTask);
            var rows=await directoryTask;
            var requestRows=await requestsTask;
            if (token.IsCancellationRequested || !customers.IsCurrent(scope)) return;

            var previous = _selectedMessage;
            _directoryRows = rows;
            _contactRequests=requestRows.Where(row=>row.State!="Accepted").ToArray();
            _selectedMessage = previous is null ? null : rows.FirstOrDefault(row => SameContact(previous, row));
            RenderDirectory();
            if (_selectedMessage is null && previous is not null) CloseRightPane();
            if (previous != _selectedMessage && !_showingShopChats) RenderDetail();
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        catch (Exception error) when (error is HttpRequestException or IOException or InvalidOperationException
            or System.Text.Json.JsonException or TaskCanceledException)
        {
            if (!token.IsCancellationRequested && customers.IsCurrent(scope))
            {
                _directoryStatus.Text = "通讯录暂时无法刷新，请重试。";
                _directoryStatus.IsVisible = true;
            }
        }
        finally
        {
            _refreshingDirectory = false;
        }
    }

    private static bool SameContact(MessageDirectoryEntry left, MessageDirectoryEntry right) =>
        left.ContactId is { } id ? right.ContactId == id : left.ThreadId == right.ThreadId;

    private void RenderDirectory()
    {
        _directoryItems.Clear();
        var pending=_contactRequests.Count(row=>row.State=="Pending");
        _directoryItems.Add(Action($"联系人申请 · {pending}",()=>{_requestsOpen=!_requestsOpen;RenderDirectory();return Task.CompletedTask;}));
        if(_requestsOpen)foreach(var request in _contactRequests){
            _directoryItems.Add(new Label{Text=$"{request.Name} · {(request.State=="Declined"?"已拒绝":request.Incoming?"收到申请":"等待对方同意")}",FontSize=12});
            if(request.State=="Pending"&&request.Incoming)_directoryItems.Add(new HorizontalStackLayout{Spacing=4,Children={Action("同意添加",()=>DecideDirectoryAsync(request.Id,true)),Action("拒绝",()=>DecideDirectoryAsync(request.Id,false))}});
        }

        var query = _directorySearch.Text?.Trim() ?? "";
        IEnumerable<MessageDirectoryEntry> source = _directoryRows;
#if WINDOWS
        source = source.Select(row => row.ContactId is { } id && _localPreviews.TryGetValue(id, out var local)
            && (!row.MessageTimeUtc.HasValue || local.Time >= AsUtc(row.MessageTimeUtc.Value))
                ? row with { Preview = local.Preview, MessageTimeUtc = local.Time } : row)
            .OrderByDescending(row => row.MessageTimeUtc);
#endif
        var rows = source.Where(row => row.Name.Contains(query, StringComparison.CurrentCultureIgnoreCase)
            || (row.Preview?.Contains(query, StringComparison.CurrentCultureIgnoreCase) ?? false)).ToArray();
        if (customers.IsCurrent(scope) && scope.IsAuthenticated)
            _directoryStatus.Text = rows.Length > 0 ? "" : _directoryRows.Length > 0 ? "没有匹配的联系人。" : "暂无联系人。";
        _directoryStatus.IsVisible = !string.IsNullOrEmpty(_directoryStatus.Text);
        foreach (var row in rows)
        {
            var (light, presence) = Presence(row);
            var name = new Label { Text = row.Name + (row.ContactId is {} device && _deviceVerification.TryGetValue(device,out var verified) ? verified ? " · 已核对" : " · 待核对" : ""), FontSize = 14, FontAttributes = FontAttributes.Bold, MaxLines = 1, LineBreakMode = LineBreakMode.TailTruncation, VerticalTextAlignment = TextAlignment.Center };
#if WINDOWS
            var identity = new Grid { ColumnSpacing = 6,
                ColumnDefinitions = [new(GridLength.Auto), new(GridLength.Star), new(GridLength.Auto), new(GridLength.Auto)] };
            identity.Add(light);
            identity.Add(name, 1);
            if (presence is not null)
                identity.Add(new Label { Text = presence, FontSize = 11, TextColor = Color.FromArgb("#748279"), VerticalTextAlignment = TextAlignment.Center }, 2);
            var stamp = row.MessageTimeUtc is { } time ? AsUtc(time).ToLocalTime() : (DateTime?)null;
            identity.Add(new Label { Text = stamp?.ToString(stamp.Value.Date == DateTime.Today ? "HH:mm" : "MM-dd HH:mm") ?? "",
                FontSize = 11, TextColor = Color.FromArgb("#748279"), VerticalTextAlignment = TextAlignment.Center }, 3);
            var summary = new Label { Text = (row.Unread ? "● " : "") + (row.Preview ?? ""), FontSize = 12,
                TextColor = Color.FromArgb("#5C6B62"), MaxLines = 1, LineBreakMode = LineBreakMode.TailTruncation };
#else
            var identity = new HorizontalStackLayout { Spacing = 6, Children = { light, name } };
            if (presence is not null)
                identity.Add(new Label { Text = presence, FontSize = 11, VerticalTextAlignment = TextAlignment.Center });
            var summary = new Grid { ColumnDefinitions = [new(GridLength.Star), new(GridLength.Auto)], ColumnSpacing = 8 };
            summary.Add(new Label { Text = (row.Unread ? "● " : "") + (row.Preview ?? ""), FontSize = 12, MaxLines = 1, LineBreakMode = LineBreakMode.TailTruncation });
            summary.Add(new Label { Text = row.MessageTimeUtc is { } time ? AsUtc(time).ToLocalTime().ToString("MM-dd HH:mm") : "", FontSize = 11 }, 1);
#endif
            var selected = _selectedMessage is { } current && SameContact(current, row);
            var button = Action("", () => SelectContactAsync(row));
            button.Padding = 0;
            button.Margin = 0;
            button.BorderWidth = 0;
            button.CornerRadius = 8;
            button.MinimumHeightRequest = row.MessageTimeUtc.HasValue ? 56 : 40;
            button.SetAppThemeColor(Button.BackgroundColorProperty, selected ? Color.FromArgb("#DFEEE5") : Colors.Transparent,
                selected ? Color.FromArgb("#32513F") : Colors.Transparent);
            SemanticProperties.SetDescription(button, string.Join("，", new[] { row.Name, presence, row.Unread ? "有未读信件" : null, row.Preview }
                .Where(value => !string.IsNullOrWhiteSpace(value))));
            var body = new VerticalStackLayout { Padding = new(8, 4), InputTransparent = true, Spacing = 2, VerticalOptions = LayoutOptions.Center };
            body.Add(identity);
            if (row.MessageTimeUtc.HasValue) body.Add(summary);
            _directoryItems.Add(new Grid { Children = { button, body } });
        }
    }

    private void RenderDetail()
    {
        if (_messageDetail.Content is VerticalStackLayout previous)
        {
            previous.Children.Remove(items);
            previous.Children.Remove(status);
        }
        var actions = new FlexLayout { Wrap = Microsoft.Maui.Layouts.FlexWrap.Wrap };
        if (scope.IsAuthenticated && customers.IsCurrent(scope))
        {
            actions.Add(Action("全部信件与通知", () => OpenLettersAsync()));
        }
        var page = new VerticalStackLayout { Padding = new(20), Spacing = 12, Children = { actions } };
        if (_showingShopChats)
        {
            page.Add(new Label { Text = "历史店铺咨询", FontSize = 16, FontAttributes = FontAttributes.Bold });
            page.Add(status);
            page.Add(items);
        }
        else if (_selectedMessage is { } row)
        {
            page.Add(new Label { Text = row.Name, FontSize = 16, FontAttributes = FontAttributes.Bold });
            if (row.Preview is { } preview)
                page.Add(new Label { Text = preview, FontSize = 14, LineBreakMode = LineBreakMode.WordWrap });
            var contactActions = new FlexLayout { Wrap = Microsoft.Maui.Layouts.FlexWrap.Wrap };
            if (row.ContactId is { } id)
            {
                contactActions.Add(Action("私聊", () => OpenPrivateChatAsync(id), primary: true));
                contactActions.Add(Action("正式信件", () => OpenContactAsync(id, contact =>
                    OpenLettersAsync(compose: true, recipient: contact.Name,contactId:contact.Id))));
                contactActions.Add(Action("合约见证", () => OpenContactAsync(id, contact =>
                    OpenWitnessAsync(contact))));
            }
            if (row.ThreadId is { } thread)
                contactActions.Add(Action("查看信件", () => OpenLettersAsync(thread)));
            page.Add(contactActions);
        }
        else
        {
            page.Add(new Label { Text = "从左侧选择联系人。", FontSize = 14 });
        }
        _messageDetail.Content = page;
    }

    private async Task SelectContactAsync(MessageDirectoryEntry row)
    {
        if (!customers.IsCurrent(scope)) return;
        if (_directoryIsOverlay) SetDirectoryVisible(false);
        if (!_showingShopChats && _selectedMessage is { } selected && SameContact(selected, row)) return;

        CloseRightPane();
        _selectedMessage = row;
        _showingShopChats = false;
        RenderDirectory();
        RenderDetail();
        if (row.ContactId is { } id) await OpenPrivateChatAsync(id);
        else if (row.ThreadId is { } thread) await OpenLettersAsync(thread);
    }

    private async Task OpenPrivateChatAsync(Guid id, Guid? thread = null)
    {
        var request = ++_paneRequest;
        await OpenContactAsync(id, contact =>
            {
                if (request != _paneRequest || _selectedMessage?.ContactId != id)
                    return Task.CompletedTask;

                var back = WorkspaceButton("返回联系人操作");
                back.Text = "⋯";
                ToolTipProperties.SetText(back, "联系人操作");
                SemanticProperties.SetDescription(back, "联系人操作");
                _privateChat = new PrivateContactView(service, customers, scope, contact, back, () =>
                {
                    return OpenContactMenuAsync(contact);
                }, thread, (preview, created) =>
                {
#if WINDOWS
                    if (!customers.IsCurrent(scope) || request != _paneRequest) return;
                    if (_localPreviews.TryGetValue(id, out var previous) && previous == (preview, created)) return;
                    _localPreviews[id] = (preview, created);
                    RenderDirectory();
#endif
                }, verificationChanged: verified=>{
                    if(!customers.IsCurrent(scope)||request!=_paneRequest)return;
                    if(_deviceVerification.TryGetValue(id,out var old)&&old==verified)return;
                    _deviceVerification[id]=verified;RenderDirectory();
                });
                _rightPane.Content = _privateChat;
                return Task.CompletedTask;
        });
    }

    private async Task OpenDirectoryMenuAsync()
    {
        var action = await OwnerPage().DisplayActionSheetAsync("通讯录", "取消", null,
            "刷新", "全部信件与通知", "正式信件", "历史店铺咨询");
        if (!customers.IsCurrent(scope)) return;
        switch (action)
        {
            case "刷新": await RefreshDirectoryAsync(); break;
            case "全部信件与通知": await OpenLettersAsync(); break;
            case "正式信件": await OpenLettersAsync(compose: true); break;
            case "历史店铺咨询": CloseRightPane(); _showingShopChats = true; RenderDetail(); await LoadAsync(); break;
        }
    }

    private async Task OpenContactMenuAsync(ContactEntry contact)
    {
        var action = await OwnerPage().DisplayActionSheetAsync(contact.Name, "取消", null,
            "写成正式信件", "合约见证", "查看信件", "联系人概览");
        if (!customers.IsCurrent(scope) || _selectedMessage?.ContactId != contact.Id) return;
        switch (action)
        {
            case "写成正式信件": await OpenLettersAsync(compose: true, recipient: contact.Name,contactId:contact.Id); break;
            case "合约见证": await OpenWitnessAsync(contact); break;
            case "查看信件": await OpenLettersAsync(_selectedMessage.ThreadId); break;
            case "联系人概览": CloseRightPane(); RenderDetail(); break;
        }
    }

    private void CloseRightPane()
    {
        ++_paneRequest;
        _privateChat?.Close();
        _privateChat = null;
        _witnessPane?.Stop();
        _witnessPane = null;
        if (_letterPane is not null)
        {
            _letterShutdown = _letterPane.StopAsync();
            _letterPane = null;
        }
        if (_rightPane.Content != _messageDetail) _rightPane.Content = _messageDetail;
    }

    private Page OwnerPage()
    {
        for (Element element = this; element is not null; element = element.Parent)
            if (element is Page page) return page;
        return Shell.Current.CurrentPage;
    }

    private void ShowRightPane(string title, View view)
    {
        var header = new Grid
        {
            Padding = new(16, 12, 12, 0), ColumnSpacing = 8,
            ColumnDefinitions = [new(GridLength.Star), new(GridLength.Auto)]
        };
        header.Add(new Label { Text = title, FontSize = 16, FontAttributes = FontAttributes.Bold, VerticalOptions = LayoutOptions.Center });
        header.Add(Action("返回联系人操作", () =>
        {
            CloseRightPane();
            return RefreshDirectoryAsync();
        }), 1);
        var panel = new Grid { RowDefinitions = [new(GridLength.Auto), new(GridLength.Star)] };
        panel.Add(header);
        panel.Add(view, 0, 1);
        _rightPane.Content = panel;
    }

    private Task OpenWitnessAsync(ContactEntry contact)
    {
        CloseRightPane();
        _witnessPane = new ContractWitnessView(service, customers, scope, contact, OwnerPage());
        ShowRightPane("合约见证", _witnessPane);
        _witnessPane.Start();
        return Task.CompletedTask;
    }

    private static (View Light, string Elapsed) Presence(MessageDirectoryEntry row)
    {
        var light = new BoxView { WidthRequest = 8, HeightRequest = 8, CornerRadius = 4,
            VerticalOptions = LayoutOptions.Center, IsVisible = row.HasPresence };
        if (!row.HasPresence) return (light, null);
        var elapsed = row.LastSeenUtc is { } last ? DateTime.UtcNow - AsUtc(last) : (TimeSpan?)null;
        var online = elapsed is { TotalSeconds: < 75 };
        light.Color = Color.FromArgb(online ? "#238851" : "#8A9790");
        var display = elapsed switch
        {
            null => null,
            { TotalSeconds: < 75 } => null,
            { TotalHours: < 1 } time => $"{(int)time.TotalMinutes}分钟前",
            { TotalDays: < 1 } time => $"{(int)time.TotalHours}小时前",
            { } time => $"{(int)time.TotalDays}天前"
        };
        SemanticProperties.SetDescription(light, online ? "在线" : display is null ? "在线状态未知" : $"离线，最近在线于{display}");
        return (light, display);
    }

    private static DateTime AsUtc(DateTime time) => DateTime.SpecifyKind(time, DateTimeKind.Utc);

    private Task OpenDirectoryManagerAsync() => customers.IsCurrent(scope) && scope.IsAuthenticated
        ? Navigation.PushModalAsync(new ContactDirectoryPage(service, customers, scope, async contact=>{
            if(!customers.IsCurrent(scope))return;await RefreshDirectoryAsync();
            var row=_directoryRows.FirstOrDefault(row=>row.ContactId==contact.Id);
            if(row is not null)await SelectContactAsync(row);
        }))
        : Task.CompletedTask;

    private async Task DecideDirectoryAsync(Guid id,bool accept)
    {
        if(lifetime is not {IsCancellationRequested:false}||!customers.IsCurrent(scope))return;
        try{await service.DecideContactAsync(id,accept,lifetime.Token);if(customers.IsCurrent(scope))await RefreshDirectoryAsync();}
        catch(OperationCanceledException){}catch(Exception error)when(error is HttpRequestException or IOException or InvalidOperationException){_directoryStatus.Text=error.Message;_directoryStatus.IsVisible=true;}
    }

    private async Task OpenContactAsync(Guid id, Func<ContactEntry, Task> action)
    {
        if (lifetime is null || lifetime.IsCancellationRequested || !customers.IsCurrent(scope)) return;
        var token = lifetime.Token;
        try
        {
            var contact = (await service.ContactsAsync(token)).FirstOrDefault(entry => entry.Id == id && entry.State == "Accepted");
            if (token.IsCancellationRequested || !customers.IsCurrent(scope)) return;
            if (contact is null)
            {
                await RefreshDirectoryAsync();
                return;
            }
            if (_selectedMessage?.ContactId == id) await action(contact);
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        catch (Exception error) when (error is HttpRequestException or IOException or InvalidOperationException or System.Text.Json.JsonException)
        {
            if (!token.IsCancellationRequested && customers.IsCurrent(scope))
                await OwnerPage().DisplayAlertAsync("站内私信", "联系人暂时无法打开，请稍后重试。", "确定");
        }
    }

    private async Task OpenLettersAsync(Guid? thread = null, bool compose = false, string recipient = null,Guid? contactId=null)
    {
        if (!customers.IsCurrent(scope) || !scope.IsAuthenticated || lifetime is not { IsCancellationRequested: false }) return;
        CloseRightPane();
        var request = _paneRequest;
        if (thread.HasValue && !compose)
        {
            try
            {
                var rows = await service.GetMessageThreadAsync(thread.Value, lifetime.Token);
                if (request != _paneRequest || !customers.IsCurrent(scope) || lifetime.IsCancellationRequested) return;
                var id = rows.Any(row => row.IsSystem || row.IsGroupBuying) ? null : rows.Select(row => row.ContactId).FirstOrDefault(value => value.HasValue);
                if (id.HasValue)
                {
                    _selectedMessage = _directoryRows.FirstOrDefault(row => row.ContactId == id);
                    if (_selectedMessage is null) { await RefreshDirectoryAsync(); _selectedMessage = _directoryRows.FirstOrDefault(row => row.ContactId == id); }
                    if (_selectedMessage is null) throw new InvalidOperationException("联系人状态已改变，请刷新通讯录。");
                    RenderDirectory();
                    await OpenPrivateChatAsync(id.Value, thread);
                }
                else
                {
                    _privateChat = new PrivateContactView(service, customers, scope, null, WorkspaceButton("返回联系人操作"), () =>
                    { CloseRightPane(); return Task.CompletedTask; }, thread);
                    _rightPane.Content = _privateChat;
                }
            }
            catch (OperationCanceledException) { }
            catch (Exception error) when (error is HttpRequestException or IOException or InvalidOperationException)
            { if (customers.IsCurrent(scope)) await OwnerPage().DisplayAlertAsync("站内私信", error.Message, "确定"); }
            return;
        }
        await _letterShutdown;
        if (request != _paneRequest || !customers.IsCurrent(scope) ||
            lifetime is not { IsCancellationRequested: false } || Handler?.MauiContext is not { } context) return;

        var viewModel = context.Services.GetRequiredService<NotificationsViewModel>();
        var parameters = new Dictionary<string, object> { ["previewSubject"] = scope.UserId };
        if (thread.HasValue) parameters["previewThreadId"] = thread.Value;
        if (compose)
        {
            parameters["composeFromDirectory"] = true;
            if (!string.IsNullOrWhiteSpace(recipient)) parameters["directoryRecipient"] = recipient;
            if(contactId.HasValue)parameters["directoryContactId"]=contactId.Value;
        }
        viewModel.ApplyQueryAttributes(parameters);
        _letterPane = new NotificationsContentView(viewModel, OwnerPage());
        _letterPane.OpenUnifiedConversation = id => OpenLettersAsync(id);
        _letterPane.ShowEmbedded(compose, thread.HasValue);
        var title = compose ? "正式信件" : thread.HasValue ? "查看信件" : "全部信件与通知";
        ShowRightPane(title, _letterPane);
        await viewModel.InitializeAsyncCommand.ExecuteAsync(null);
    }

    private void ClearDirectory()
    {
        CloseRightPane();
#if WINDOWS
        _localPreviews.Clear();
#endif
        _deviceVerification.Clear();
        _contactRequests = [];
        _directoryRows = [];
        _selectedMessage = null;
        _showingShopChats = false;
        _directorySearch.Text = "";
        _directoryItems.Clear();
        _directoryStatus.Text = "账号已变更，请重新打开站内私信。";
        _directoryStatus.IsVisible = true;
        RenderDetail();
    }
}
#endif
