using System.Diagnostics.CodeAnalysis;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using eShop.Chat;
using eShop.ClientApp.Services.Identity;
using eShop.ClientApp.Services.Shops;

namespace eShop.ClientApp.Views;

internal sealed class PrivateContactPage : ContentPage
{
    private readonly PrivateContactView _chat;

    public PrivateContactPage(ShopRegistrationService service, CustomerContext customers, CustomerContext.Scope scope, ContactEntry contact,
        OrderWitnessScope order = null)
    {
        Title = "私密聊天";
        _chat = new PrivateContactView(service, customers, scope, contact, new Button { Text = "关闭" }, () => Navigation.PopModalAsync(),order:order);
        Content = _chat;
    }

    protected override void OnDisappearing()
    {
        _chat.Close();
        base.OnDisappearing();
    }
}

internal sealed class PrivateContactView : ContentView
{
    private readonly View _view;
    private readonly CustomerContext _customers;
    private readonly CustomerContext.Scope _scope;
    private readonly CancellationTokenSource _lifetime = new();
    private readonly Label _status = new() {IsVisible = false, FontSize = 12};
#if WINDOWS
    private readonly Label _connection = new() { Text = "连接中…", FontSize = 11, MaxLines = 1,
        LineBreakMode = LineBreakMode.TailTruncation, MaximumWidthRequest = 240,
        TextColor = Color.FromArgb("#647269"), VerticalOptions = LayoutOptions.Center };
    private readonly BoxView _connectionLight = new() { WidthRequest = 6, HeightRequest = 6,
        CornerRadius = 3, Color = Color.FromArgb("#7A8780"), VerticalOptions = LayoutOptions.Center };
    private readonly Border _connectionBadge = new() { Padding = new(9, 4), StrokeThickness = 0,
        BackgroundColor = Color.FromArgb("#EEF1EF"), VerticalOptions = LayoutOptions.Center,
        StrokeShape = new Microsoft.Maui.Controls.Shapes.RoundRectangle { CornerRadius = 14 } };
#endif
    private bool _closed;

    [DynamicDependency(DynamicallyAccessedMemberTypes.PublicMethods, typeof(Bridge))]
    public PrivateContactView(ShopRegistrationService service, CustomerContext customers, CustomerContext.Scope scope,
        ContactEntry contact, Button close, Func<Task> closeChat, Guid? thread = null,
        Action<string, DateTime> previewChanged = null, string consultationName = null, Action<bool> verificationChanged = null,
        OrderWitnessScope order = null)
    {
        _customers = customers;
        _scope = scope;
        var bridge = new Bridge(service, customers, scope, contact, _lifetime.Token, PrintReceipt, thread, consultationName,order,
            async (state, connection, preview, created, verified) => await MainThread.InvokeOnMainThreadAsync(() =>
            {
                if (_closed || !customers.IsCurrent(scope)) return;
#if WINDOWS
                _connection.Text = state;
                var foreground = Color.FromArgb(connection == "online" ? "#0E6B5C" : connection == "warning" ? "#966014" : "#647269");
                _connection.TextColor = foreground;
                _connectionLight.Color = foreground;
                _connectionBadge.BackgroundColor = Color.FromArgb(connection == "online" ? "#E2F2EC" : connection == "warning" ? "#FFF1DA" : "#EEF1EF");
                SemanticProperties.SetDescription(_connectionBadge, state);
#endif
                if (created is { } time) previewChanged?.Invoke(preview, time);
                verificationChanged?.Invoke(verified);
            }));
#if WINDOWS
        _view = new PrivateChatWindowsView(bridge.Context, bridge.Query, issue =>
        {
            _status.Text = issue;
            _status.IsVisible = true;
        });
#else
#if ANDROID
        var hybrid = new PrivateChatAndroidView {HybridRoot = "privatechat", DefaultFile = "native.html"};
#else
        var hybrid = new HybridWebView {HybridRoot = "privatechat", DefaultFile = "native.html"};
#endif
        hybrid.SetInvokeJavaScriptTarget(bridge);
        _view = hybrid;
#endif
        close.Clicked += async (_, _) => await closeChat();
        var header = new Grid {ColumnDefinitions = {new(GridLength.Star),new(GridLength.Auto)}};
#if WINDOWS
        header.ColumnDefinitions.Insert(1, new ColumnDefinition(GridLength.Auto));
        header.Padding = new(16, 6);
        header.ColumnSpacing = 12;
        _connectionBadge.Content = new HorizontalStackLayout { Spacing = 6, Children = { _connectionLight, _connection } };
        header.Add(new HorizontalStackLayout { Spacing = 14, Children = {
            new Label { Text = contact?.Name ?? "信件与通知", FontSize = 16, FontAttributes = FontAttributes.Bold, VerticalOptions = LayoutOptions.Center }, _connectionBadge } });
        var security = new Button { Text = "\uE72E", FontFamily = "Segoe MDL2 Assets", FontSize = 18, WidthRequest = 36, HeightRequest = 36,
            Padding = 0, BackgroundColor = Colors.Transparent, TextColor = Color.FromArgb("#527363") };
        SemanticProperties.SetDescription(security, "加密与离线留言说明");
        ToolTipProperties.SetText(security, "消息保存在双方设备；离线留言留在发送端，收到对方设备确认后才显示已送达。");
        security.Clicked += async (_, _) => await Shell.Current.CurrentPage.DisplayAlertAsync("会话安全",
            "双方核对设备后使用加密会话。消息保存在双方设备；离线留言留在发送端，双方恢复连接后自动补送。在线状态不代表已送达。见证仍须双方核对并确认同一内容后，平台才保存所选内容。", "知道了");
        header.Add(security, 1);
        header.Add(close, 2);
        var page = new Grid { RowDefinitions = {new(GridLength.Auto),new(GridLength.Auto),new(GridLength.Star)}};
#else
        header.Add(new Label { Text = contact?.Name ?? "信件与通知", FontSize = 16, VerticalOptions = LayoutOptions.Center });
        header.Add(close,1);
        var page = new Grid {Padding = 12, RowDefinitions = {new(GridLength.Auto),new(GridLength.Auto),new(GridLength.Star)}};
#endif
        page.Add(header);
        page.Add(_status,0,1);
        page.Add(_view,0,2);
        Content = page;
        _customers.Changed += AccountChanged;
    }

    private bool PrintReceipt() => _view.Handler switch
    {
#if WINDOWS
        PrivateChatWindowsHandler windows => windows.PrintReceipt(),
#elif ANDROID
        PrivateChatAndroidHandler android => android.PrintReceipt(),
#endif
        _ => false
    };

    public void Close()
    {
        if (_closed) return;
        _closed = true;
        _customers.Changed -= AccountChanged;
        _lifetime.Cancel();
        _view.Handler?.DisconnectHandler();
        _lifetime.Dispose();
    }

    private void AccountChanged()
    {
        if (_customers.IsCurrent(_scope)) return;
        MainThread.BeginInvokeOnMainThread(() =>
        {
            Close();
            _view.IsVisible = false;
            _status.Text = "账号已切换，请重新打开通讯录。";
            _status.IsVisible = true;
        });
    }

    private sealed class Bridge(ShopRegistrationService service,CustomerContext customers,CustomerContext.Scope scope,
        ContactEntry contact,CancellationToken ct,Func<bool> printReceipt,Guid? thread,string consultationName,OrderWitnessScope order,
        Func<string, string, string, DateTime?, bool, Task> presentation)
    {
        private void CheckScope()
        {
            ct.ThrowIfCancellationRequested();
            if (!customers.IsCurrent(scope) || !scope.IsAuthenticated) throw new OperationCanceledException();
        }

        public string Context()
        {
            CheckScope();
            var key = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(scope.Environment.Identity + "\n" + scope.UserId)));
            return (contact?.Id.ToString("D") ?? "") + "|" + key + "|" + (contact?.Name ?? "信件与通知");
        }

        public async Task<string> Query(string action,string body)
        {
            CheckScope();
#if WINDOWS || ANDROID
            if (action is "attachment-pick" or "attachment-save")
                return await RunAttachmentActionAsync(action,body);
#endif
            if (body.Length > 64 * 1024) return "400";
            if (action == "consultation")
                return "200\n" + new System.Text.Json.Nodes.JsonObject { ["name"] = consultationName,
                    ["order"] = OrderNode() }.ToJsonString();
            // Presentation stays inside this process; never forward local chat summaries to the service.
            if (action == "local-presentation")
            {
                using var input = JsonDocument.Parse(body);
                var state = input.RootElement.GetProperty("state").GetString() ?? "";
                var connection = input.RootElement.TryGetProperty("connection", out var status) ? status.GetString() : "idle";
                var preview = input.RootElement.GetProperty("preview").GetString() ?? "";
                DateTime? created = input.RootElement.TryGetProperty("created", out var stamp) && stamp.TryGetDateTime(out var time)
                    ? time.ToUniversalTime() : null;
                if (state.Length > 120 || preview.Length > 160 || connection is not ("online" or "idle" or "warning")) return "400";
                var verified = contact is not null && input.RootElement.TryGetProperty("verified",out var verification) && verification.ValueKind==JsonValueKind.True;
                await presentation(state, connection, preview, contact is null ? null : created, verified);
                CheckScope();
                return "200\ntrue";
            }
            if (action is "letters" or "letters-read" or "letters-file")
                return await LetterActionAsync(action, body);
            if (contact is null) return "403\n请先取得联系人同意并核对设备。";
            if (action is "forward-targets" or "forward-olm")
            {
                try
                {
                    if (action == "forward-targets")
                    {
                        var contacts = await service.ContactsAsync(ct);
                        CheckScope();
                        var rows = new System.Text.Json.Nodes.JsonArray();
                        foreach (var row in contacts.Where(row => row.State == "Accepted"))
                            rows.Add(new System.Text.Json.Nodes.JsonObject { ["id"] = row.Id.ToString("D"), ["name"] = row.Name });
                        return "200\n" + rows.ToJsonString();
                    }
                    using var input = JsonDocument.Parse(body);
                    var target = input.RootElement.GetProperty("contactId").GetGuid();
                    var command = input.RootElement.GetProperty("action").GetString() ?? "";
                    if (command is not ("state" or "keys" or "claim" or "confirmed" or "send" or "receive"
                        or "delivery-settings" or "mail-list" or "mail-begin" or "mail-put" or "mail-commit" or "mail-status" or "mail-fetch" or "mail-ack")) return "400";
                    // The service checks the current account's accepted contact on every command.
                    var result = await service.PrivateOlmAsync(target,command,input.RootElement.GetProperty("input").GetRawText(),ct);
                    CheckScope();
                    return "200\n" + result;
                }
                catch (ChatRequestException issue) { return ((int)issue.Status).ToString() + "\n" + issue.Message; }
                catch (Exception issue) when (issue is IOException or HttpRequestException or JsonException or FormatException)
                { return "503\n联系人连接暂不可用。"; }
            }
            if (action is "receipt-copy" or "receipt-export" or "receipt-print")
                return await RunReceiptActionAsync(action,body);
            if (action is not ("state" or "keys" or "claim" or "confirmed" or "send" or "receive"
                or "delivery-settings" or "mail-list" or "mail-begin" or "mail-put" or "mail-commit" or "mail-status" or "mail-fetch" or "mail-ack"
                or "excerpt-list" or "excerpt-start" or "excerpt-confirm" or "excerpt-decline" or "excerpt-withdraw" or "excerpt-receipt"))
                return "400";
            try
            {
                if(action=="excerpt-start"&&order is not null)
                {
                    var input=System.Text.Json.Nodes.JsonNode.Parse(body)?.AsObject() ?? throw new JsonException();
                    input["order"]=OrderNode();
                    body=input.ToJsonString();
                }
                var result = await service.PrivateOlmAsync(contact.Id,action,body,ct);
                CheckScope();
                return "200\n" + result;
            }
            catch (ChatRequestException error) { return ((int)error.Status).ToString() + "\n" + error.Message; }
            catch (Exception error) when (error is IOException or HttpRequestException or JsonException)
            { return "503\n聊天连接暂不可用。"; }
        }

        private System.Text.Json.Nodes.JsonObject? OrderNode()=>order is null?null:new()
        {
            ["purpose"]=order.Purpose,["shopId"]=order.ShopId,["orderId"]=order.OrderId.ToString("D"),["version"]=order.Version.ToString("D")
        };

#if WINDOWS || ANDROID
        private async Task<string> RunAttachmentActionAsync(string action,string body)
        {
            if (contact is null || body.Length > 3 * 1024 * 1024) return "400\n附件操作无效。";
            try
            {
                return await MainThread.InvokeOnMainThreadAsync(async () =>
                {
                    CheckScope();
                    using var input=JsonDocument.Parse(body);
                    if(action=="attachment-pick")
                    {
                        var images=input.RootElement.TryGetProperty("images",out var value)&&value.GetBoolean();
                        var options=new PickOptions { PickerTitle=images?"选择私聊图片":"选择私聊文件" };
                        if(images)options.FileTypes=new FilePickerFileType(new Dictionary<DevicePlatform,IEnumerable<string>> {
                            [DevicePlatform.WinUI]=[".png",".jpg",".jpeg",".gif",".webp",".bmp"],
                            [DevicePlatform.Android]=["image/png","image/jpeg","image/gif","image/webp","image/bmp"] });
                        var selected=((await FilePicker.Default.PickMultipleAsync(options))??[]).ToArray();
                        CheckScope();
                        if(selected.Length>6)return "400\n每条消息最多选择 6 个附件。";
                        var files=new System.Text.Json.Nodes.JsonArray();long total=0;
                        foreach(var file in selected)
                        {
                            await using var stream=await file.OpenReadAsync();
                            using var memory=new MemoryStream();var buffer=new byte[64*1024];int count;
                            while((count=await stream.ReadAsync(buffer,ct))>0)
                            {
                                if(memory.Length+count>2*1024*1024)return "400\n单个附件不能超过 2 MB。";
                                await memory.WriteAsync(buffer.AsMemory(0,count),ct);
                            }
                            total+=memory.Length;if(total>6*1024*1024)return "400\n附件合计不能超过 6 MB。";
                            files.Add(new System.Text.Json.Nodes.JsonObject { ["id"]=Guid.NewGuid().ToString("D"),
                                ["name"]=Path.GetFileName(file.FileName),["type"]=file.ContentType??"application/octet-stream",
                                ["size"]=memory.Length,["data"]=Convert.ToBase64String(memory.ToArray()) });
                        }
                        CheckScope();return "200\n"+files.ToJsonString();
                    }
                    var name=input.RootElement.GetProperty("name").GetString();
                    var data=input.RootElement.GetProperty("data").GetString();
                    if(string.IsNullOrWhiteSpace(name)||name.Length>120||name!=Path.GetFileName(name)||name.IndexOfAny(Path.GetInvalidFileNameChars())>=0||
                        data is null||data.Length>2796204)return "400\n附件信息无效。";
                    var bytes=Convert.FromBase64String(data);if(bytes.Length>2*1024*1024)return "400\n附件过大。";
                    using var content=new MemoryStream(bytes);
                    var result=await CommunityToolkit.Maui.Storage.FileSaver.Default.SaveAsync(name,content,ct);
                    CheckScope();return result.IsSuccessful?"200\ntrue":"200\nfalse";
                });
            }
            catch(OperationCanceledException){return "200\n"+(action=="attachment-pick"?"[]":"false");}
            catch(Exception error) when(error is IOException or UnauthorizedAccessException or InvalidOperationException or
                JsonException or FormatException or KeyNotFoundException or NotSupportedException or ArgumentException)
            {return "400\n未完成本机附件操作，请重试。";}
        }
#endif

        private async Task<string> LetterActionAsync(string action, string body)
        {
            try
            {
                var rows = contact is not null ? await service.ContactLettersAsync(contact.Id, ct)
                    : thread is { } threadId ? await service.GetMessageThreadAsync(threadId, ct) : [];
                CheckScope();
                if (thread is { } focus && !rows.Any(row => row.ThreadId == focus))
                    return "404\n信件不存在或无权查看。";
                if (action == "letters")
                {
                    var array = new System.Text.Json.Nodes.JsonArray();
                    foreach (var row in rows)
                    {
                        var attachments = new System.Text.Json.Nodes.JsonArray();
                        foreach (var file in row.Attachments)
                            attachments.Add(new System.Text.Json.Nodes.JsonObject { ["id"] = file.Id.ToString("D"), ["fileName"] = file.FileName });
                        array.Add(new System.Text.Json.Nodes.JsonObject {
                            ["id"] = row.Id.ToString("D"), ["threadId"] = row.ThreadId.ToString("D"),
                            ["subject"] = row.Subject, ["text"] = row.Text, ["fromName"] = row.FromName,
                            ["createdOnUtc"] = DateTime.SpecifyKind(row.CreatedOnUtc, DateTimeKind.Utc).ToString("O"),
                            ["isRead"] = row.IsRead, ["isIncoming"] = row.IsIncoming,
                            ["isSystem"] = row.IsSystem || row.IsGroupBuying, ["attachments"] = attachments });
                    }
                    return "200\n" + new System.Text.Json.Nodes.JsonObject { ["thread"] = thread?.ToString("D"), ["rows"] = array }.ToJsonString();
                }
                using var input = JsonDocument.Parse(body);
                if (action == "letters-read")
                {
                    var target = input.RootElement.GetProperty("thread").GetGuid();
                    if (!rows.Any(row => row.ThreadId == target)) return "404";
                    await service.ReadMessageThreadAsync(target, ct);
                    CheckScope();
                    return "200\ntrue";
                }
                var fileId = input.RootElement.GetProperty("id").GetGuid();
                var info = rows.SelectMany(row => row.Attachments).FirstOrDefault(file => file.Id == fileId);
                if (info is null) return "404";
                var fileData = await service.GetAttachmentAsync(fileId, ct);
                CheckScope();
                var folder = Path.Combine(FileSystem.CacheDirectory, "conversation-attachments",
                    Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(scope.Environment.Identity + "\n" + scope.UserId))));
                Directory.CreateDirectory(folder);
                var path = Path.Combine(folder, fileId.ToString("N") + "-" + Path.GetFileName(fileData.FileName));
                await File.WriteAllBytesAsync(path, fileData.Content, ct);
                CheckScope();
                await MainThread.InvokeOnMainThreadAsync(() => Launcher.Default.OpenAsync(new OpenFileRequest("信件附件", new ReadOnlyFile(path))));
                return "200\ntrue";
            }
            catch (ChatRequestException error) { return ((int)error.Status).ToString() + "\n" + error.Message; }
            catch (Exception error) when (error is IOException or HttpRequestException or JsonException or InvalidOperationException or KeyNotFoundException)
            { return "503\n历史信件暂时无法读取，请重新打开会话。"; }
        }

        private async Task<string> RunReceiptActionAsync(string action,string body)
        {
            try
            {
                var done = await MainThread.InvokeOnMainThreadAsync(async () =>
                {
                    CheckScope();
                    if (action == "receipt-print") return printReceipt();
                    using var input = JsonDocument.Parse(body);
                    if (!input.RootElement.TryGetProperty("id",out var value) || !value.TryGetGuid(out var id))
                        throw new JsonException();
                    if (action == "receipt-copy")
                    {
                        await Clipboard.Default.SetTextAsync(id.ToString("D"));
                        return true;
                    }
                    var text = input.RootElement.GetProperty("text").GetString();
                    if (string.IsNullOrEmpty(text) || text.Length > 12000) throw new JsonException();
                    using var stream = new MemoryStream(Encoding.UTF8.GetBytes(text));
                    var saved = await CommunityToolkit.Maui.Storage.FileSaver.Default.SaveAsync($"聊天片段见证记录-{id:D}.txt",stream,ct);
                    return saved.IsSuccessful;
                });
                return done ? "200\ntrue" : "200\nfalse";
            }
            catch (Exception error) when (error is JsonException or InvalidOperationException or IOException or
                OperationCanceledException or UnauthorizedAccessException or KeyNotFoundException)
            { return "400\n未完成本地见证操作。"; }
        }
    }
}
