#nullable enable
using System.Globalization;
using eShop.Chat;
using eShop.ClientApp.Services.Identity;
using eShop.ClientApp.Services.Shops;
using eShop.LocalCommerce;
using static eShop.LocalCommerce.LocalListingCategory;

namespace eShop.ClientApp.Views;

internal sealed class LocalListingsPage(ILocalListingService service, CustomerContext customers,
    CustomerContext.Scope scope, Func<ContactEntry, Task>? openContact = null) : ContentPage
{
    private readonly VerticalStackLayout _body = new() { Padding = 16, Spacing = 10 };
    private readonly Entry _region = Field("地区行政编码", "region", 6, Keyboard.Numeric);
    private readonly Picker _category = new()
    {
        Title = "类目", AutomationId = "listing-category", ItemsSource = All.Select(row => row.Name).ToArray(), SelectedIndex = 0
    };
    private readonly Label _status = BusinessPageTypography.Body("", "listing-status");
    private CancellationTokenSource? _lifetime;
    private bool _busy;

    protected override void OnAppearing()
    {
        base.OnAppearing();
        _lifetime = new();
        customers.Changed += OnAccountChanged;
        if (!customers.IsCurrent(scope)) { ClearForNewAccount(); return; }
        if (Content is null)
        {
            Title = "便民信息";
            BusinessPageTypography.ApplyPageTitle(this);
            if (OperatingSystem.IsAndroid() && Parent is NavigationPage && NavigationPage.GetTitleView(this) is Label title)
                title.TextColor = Colors.White;
            Content = new ScrollView { Content = _body };
            ShowList([]);
        }
    }

    protected override void OnDisappearing()
    {
        customers.Changed -= OnAccountChanged;
        _lifetime?.Cancel();
        _lifetime?.Dispose();
        _lifetime = null;
        base.OnDisappearing();
    }

    private void OnAccountChanged()
    {
        if (!customers.IsCurrent(scope)) Dispatcher.Dispatch(ClearForNewAccount);
    }

    private void ClearForNewAccount()
    {
        _lifetime?.Cancel();
        _body.Clear();
        _body.Add(BusinessPageTypography.Body("账号已切换，请重新打开便民信息。"));
    }

    private LocalListingCategory Category => All[Math.Max(0, _category.SelectedIndex)];

    private void Start(string title)
    {
        _body.Clear();
        _status.Text = "";
        _body.Add(BusinessPageTypography.Title(title));
        _body.Add(_status);
    }

    private void ShowList(LocalListing[] items, int page = 0, bool loaded = false)
    {
        Start("信息列表");
        _body.Add(BusinessPageTypography.Body("地区行政编码"));
        _body.Add(_region);
        _body.Add(_category);
        _body.Add(Action("查看信息", "search", ct => LoadListAsync(0, ct)));
        if (scope.IsAuthenticated)
        {
            _body.Add(Action("发布信息", "publish-form", _ => { ShowPublish(); return Task.CompletedTask; }));
            _body.Add(Action("我的发布", "mine", ct => ShowMineAsync(0, ct)));
        }
        foreach (var item in items)
            _body.Add(Action($"{item.Title} · {PriceLabel(item.Details)}", $"open-{item.Id:D}", ct => ShowDetailAsync(item.Id, ct)));
        if (loaded && items.Length == 0) _status.Text = "该地区暂无公开信息。";
        AddPagination(page, items.Length, LoadListAsync);
    }

    private async Task LoadListAsync(int page, CancellationToken ct)
    {
        var items = await service.ListLocalListingsAsync(_region.Text ?? "", Category.Key, page, ct);
        Check(ct);
        ShowList(items, page, loaded: true);
    }

    private async Task ShowDetailAsync(Guid id, CancellationToken ct)
    {
        var item = await service.PublicLocalListingAsync(id, ct);
        Check(ct);
        Start("信息详情");
        _body.Add(Action("返回信息列表", "back-list", token => LoadListAsync(0, token)));
        if (item is null)
        {
            _status.Text = "该信息已停止公开，或不存在。";
            return;
        }
        _body.Add(BusinessPageTypography.Section(item.Title, "listing-title"));
        _body.Add(BusinessPageTypography.Body($"{PriceLabel(item.Details)} · 仅供联系参考"));
        _body.Add(BusinessPageTypography.Body(item.Description));
        _body.Add(BusinessPageTypography.Body($"{RoleLabel(item.Details.Role)} · {item.Region} {item.Details.Location} {item.Details.Schedule}"));
        _body.Add(BusinessPageTypography.Body($"公开至 {item.ExpiresAt.ToOffset(TimeSpan.FromHours(8)):yyyy-MM-dd HH:mm}"));
        if (!item.CanContact) return;
        if (!scope.IsAuthenticated) _body.Add(BusinessPageTypography.Body("登录后可联系发布者。"));
        else _body.Add(Action("联系发布者", "contact", async token =>
        {
            if (await service.PublicLocalListingAsync(id, token) is null)
            {
                await ShowDetailAsync(id, token);
                return;
            }
            Check(token);
            var contact = await service.ContactLocalListingAsync(id, token);
            Check(token);
            _status.Text = contact.State switch
            {
                "Accepted" => "已是联系人，可打开私聊。",
                "Pending" => "联系人申请待确认，对方同意并核对设备后可发起私聊。",
                _ => "联系人申请暂未通过。"
            };
            if (contact.State == "Accepted" && openContact is not null &&
                !_body.Children.OfType<Button>().Any(button => button.AutomationId == "open-chat"))
                _body.Add(Action("打开私聊", "open-chat", _ => openContact(contact)));
        }));
    }

    private async Task ShowMineAsync(int page, CancellationToken ct)
    {
        var items = await service.MyLocalListingsAsync(page, ct);
        Check(ct);
        Start("我的发布");
        _body.Add(Action("返回信息列表", "back-list", _ => { ShowList([]); return Task.CompletedTask; }));
        foreach (var item in items)
        {
            _body.Add(BusinessPageTypography.Section(item.Title, $"listing-mine-{item.Id:D}"));
            _body.Add(BusinessPageTypography.Body($"{StatusLabel(item.Status)} · {PriceLabel(item.Details)}", $"listing-state-{item.Id:D}"));
            if (item.Status == "active")
                _body.Add(Action("查看公开详情", $"open-{item.Id:D}", token => ShowDetailAsync(item.Id, token)));
            if (item.Status != "withdrawn")
                _body.Add(Action("撤回信息", $"withdraw-{item.Id:D}", async token =>
                {
                    await service.WithdrawLocalListingAsync(item.Id, token);
                    await ShowMineAsync(page, token);
                    _status.Text = "已撤回，公开列表和详情已停止显示。";
                }));
        }
        if (items.Length == 0) _status.Text = "暂无发布记录。";
        AddPagination(page, items.Length, ShowMineAsync);
    }

    private void ShowPublish()
    {
        var category = Category;
        Start($"发布信息 · {category.Name}");
        _body.Add(Action("返回信息列表", "back-list", _ => { ShowList([]); return Task.CompletedTask; }));
        var role = new Picker { Title = "发布身份", ItemsSource = category.Roles.Select(RoleLabel).ToArray(), SelectedIndex = 0 };
        var fields = new Dictionary<string, Entry>();
        void AddField(string caption, string key, int length, Keyboard? keyboard = null, string? initial = null)
        {
            _body.Add(BusinessPageTypography.Body(caption));
            var entry = Field(caption, key, length, keyboard);
            if (initial is not null) entry.Text = initial;
            fields.Add(key, entry);
            _body.Add(entry);
        }
        string? Value(string field) => fields.TryGetValue(field, out var entry) ? entry.Text : null;
        AddField("标题", "title", 80);
        AddField("地区行政编码", "publish-region", 6, Keyboard.Numeric, _region.Text);
        _body.Add(BusinessPageTypography.Body("发布身份"));
        _body.Add(role);
        AddField("片区或地点", "location", 160);
        AddField("可联系时段", "schedule", 120);
        if (category.Roles.Any(value => NeedsAuthorization(category.Key, value)))
        {
            AddField("授权主体", "subject", 160);
            AddField("平台审核授权编号", "authorization", 36);
        }
        _body.Add(BusinessPageTypography.Body("说明"));
        var description = new Editor { Placeholder = "说明", AutomationId = "listing-description", MaxLength = 1500, MinimumHeightRequest = 80 };
        _body.Add(description);
        AddField("参考价起", "from", 12, Keyboard.Numeric);
        AddField("参考价止", "to", 12, Keyboard.Numeric);
        var unit = new Picker { Title = "参考价单位", ItemsSource = new[] { "请选择" }.Concat(category.Units.Select(UnitLabel)).ToArray(), SelectedIndex = 0, AutomationId = "listing-unit" };
        _body.Add(unit);
        AddField("有效天数", "days", 2, Keyboard.Numeric, "7");
        var request = Guid.NewGuid();
        _body.Add(Action("确认发布", "publish", async ct =>
        {
            var authorizationText = Value("authorization");
            Guid? authorization = Guid.TryParse(authorizationText, out var parsed) ? parsed : null;
            if (!string.IsNullOrWhiteSpace(authorizationText) && authorization is null)
                throw new FormatException("请填写有效的授权编号。");
            if (!int.TryParse(Value("days"), out var days)) throw new FormatException("请填写有效天数。");
            var item = await service.PublishLocalListingAsync(new(request, category.Key, Value("publish-region") ?? "",
                Value("title") ?? "", description.Text ?? "", days, category.Roles[Math.Max(role.SelectedIndex, 0)],
                Value("subject"), Value("location"), Value("schedule"), ReadMoney(Value("from")), ReadMoney(Value("to")),
                unit.SelectedIndex <= 0 ? null : category.Units[unit.SelectedIndex - 1], authorization), ct);
            Check(ct);
            _region.Text = item.Region;
            await ShowDetailAsync(item.Id, ct);
        }));
    }

    private void AddPagination(int page, int count, Func<int, CancellationToken, Task> select)
    {
        if (page > 0) _body.Add(Action("上一页", "prev", ct => select(page - 1, ct)));
        if (count == 24 && page < 100) _body.Add(Action("下一页", "next", ct => select(page + 1, ct)));
    }

    private static decimal? ReadMoney(string? text) => string.IsNullOrWhiteSpace(text) ? null :
        decimal.TryParse(text, NumberStyles.AllowDecimalPoint, CultureInfo.CurrentCulture, out var amount)
            ? amount : throw new FormatException("请填写有效的参考价。");

    private Button Action(string text, string id, Func<CancellationToken, Task> execute)
    {
        var primary = id is "search" or "publish" or "contact" or "open-chat";
        var button = new Button
        {
            Text = text, AutomationId = $"listing-{id}", FontSize = BusinessPageTypography.BodySize,
            CornerRadius = 8, MinimumHeightRequest = 44
        };
        button.SetAppThemeColor(BackgroundColorProperty, Color.FromArgb(primary ? "#15563C" : "#EDF4EF"),
            Color.FromArgb(primary ? "#91D3AB" : "#293A32"));
        button.SetAppThemeColor(Button.TextColorProperty, primary ? Colors.White : Color.FromArgb("#204737"),
            Color.FromArgb(primary ? "#133725" : "#E3F3EA"));
        button.Clicked += async (_, _) =>
        {
            if (_busy || _lifetime is not { } lifetime) return;
            var ct = lifetime.Token;
            _busy = true;
            try { Check(ct); _status.Text = ""; await execute(ct); }
            catch (OperationCanceledException) when (ct.IsCancellationRequested || !customers.IsCurrent(scope)) { }
            catch (Exception error) when (error is InvalidOperationException or FormatException or HttpRequestException or TaskCanceledException)
            {
                if (!ct.IsCancellationRequested && customers.IsCurrent(scope))
                    _status.Text = error is FormatException or InvalidOperationException ? error.Message : "便民信息服务暂不可用，请稍后重试。";
            }
            finally { _busy = false; }
        };
        return button;
    }

    private void Check(CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        if (!customers.IsCurrent(scope)) throw new OperationCanceledException();
    }

    private static Entry Field(string caption, string id, int length, Keyboard? keyboard = null) => new()
    {
        Placeholder = caption, AutomationId = $"listing-{id}", MaxLength = length,
        Keyboard = keyboard ?? Keyboard.Default, FontSize = BusinessPageTypography.BodySize
    };
}
