using eShop.ClientApp.Services.Identity;
using eShop.ClientApp.Services.Shops;
using eShop.Community;

namespace eShop.ClientApp.Views;

public sealed class CommunityServiceView : ContentPageBase
{
    private readonly ShopRegistrationService _service;
    private readonly CustomerContext _customers;
    private readonly VerticalStackLayout _body = new() { Padding = 16, Spacing = 12 };
    private readonly VerticalStackLayout _items=new() {Spacing=16};
    private readonly Label _message=BusinessPageTypography.Body("");
    private CancellationTokenSource _lifetime=new();
    private CustomerContext.Scope _account;
    private bool _busy;
    protected override bool RefreshCurrencyOnAppearing => false;
    public CommunityServiceView(ShopRegistrationService service,CustomerContext customers)
    {
        _service = service;
        _customers = customers;
        Title = "本小区服务";
        _body.Add(_message);
        _body.Add(Action("刷新", Load));
        _body.Add(_items);
        Content = new ScrollView { Content = _body };
        TaskPageNavigation.Attach(this);
    }
    protected override async void OnAppearing()
    {
        base.OnAppearing();
        _lifetime.Dispose();
        _lifetime = new();
        _account = _customers.Current.Scope;
        _busy = false;
        _items.Clear();
        _customers.Changed += IdentityChanged;
        if (_account.IsAuthenticated)
            await Run(Load);
        else
            _message.Text = "请先登录平台账号，再打开本小区服务。";
    }

    protected override void OnDisappearing()
    {
        _customers.Changed -= IdentityChanged;
        _lifetime.Cancel();
        _items.Clear();
        _message.Text = "";
        base.OnDisappearing();
    }

    private void IdentityChanged() => Dispatcher.Dispatch(() =>
    {
        if (_lifetime.IsCancellationRequested || _customers.IsCurrent(_account)) return;
        _lifetime.Cancel();
        _items.Clear();
        _message.Text = "账号或后端已切换，请重新打开小区服务。";
    });

    private async Task Run(Func<CancellationToken, Task> action)
    {
        var request = _lifetime.Token;
        if (_busy || request.IsCancellationRequested || !_account.IsAuthenticated || !_customers.IsCurrent(_account)) return;
        _busy = true;
        _message.Text = "";
        try { await action(request); }
        catch (OperationCanceledException) when (request.IsCancellationRequested) { }
        catch (Exception error)
        {
            if (!request.IsCancellationRequested && _customers.IsCurrent(_account))
                _message.Text = error is ShopOperationsRequestException or InvalidOperationException
                    ? error.Message : "服务暂不可用，请稍后重试。";
        }
        finally { if (request == _lifetime.Token) _busy = false; }
    }

    private Button Action(string title, Func<CancellationToken, Task> action, bool primary = false)
    {
        var button = new Button
        {
            Text = title, FontSize = 14, MinimumHeightRequest = 44,
            HorizontalOptions = LayoutOptions.Start
        };
        if (primary)
        {
            button.BackgroundColor = (Color)Application.Current.Resources["AccentColor"];
            button.TextColor = Colors.White;
        }
        else
        {
            button.SetAppThemeColor(Button.BackgroundColorProperty, Color.FromArgb("#E9F1EF"), Color.FromArgb("#26332C"));
            button.SetAppThemeColor(Button.TextColorProperty, (Color)Application.Current.Resources["LightFontColor"], (Color)Application.Current.Resources["DarkFontColor"]);
        }
        button.Clicked += async (_, _) => await Run(action);
        return button;
    }

    private async Task Submit(CommunityServiceDistrict district, Picker kind, Entry title, Editor detail, CancellationToken ct)
    {
        if (kind.SelectedItem is not string type || string.IsNullOrWhiteSpace(title.Text) || string.IsNullOrWhiteSpace(detail.Text))
        {
            _message.Text = "请选择服务类型，并填写事项名称和具体情况。";
            return;
        }

        await _service.CommunityAsync<CommunityDistrict>($"/customer-service/{district.Id:D}", ct,
            new() { Action = "service-work", Kind = type, Name = title.Text, Text = detail.Text });
        ct.ThrowIfCancellationRequested();
        await Load(ct);
        if (!ct.IsCancellationRequested && _customers.IsCurrent(_account))
            _message.Text = "已提交给本小区团长。";
    }

    private async Task Load(CancellationToken ct)
    {
        _items.Clear();
        var result = await _service.CommunityAsync<CommunityServiceSnapshot>("/customer-service", ct);
        ct.ThrowIfCancellationRequested();
        if (!_customers.IsCurrent(_account)) return;
        if (result.Districts.SingleOrDefault() is not { } district)
        {
            _items.Add(BusinessPageTypography.Body("尚未确认您在试点小区的服务关系，请联系平台或本小区团长核实。"));
            return;
        }

        _items.Add(BusinessPageTypography.Section($"{district.Name} · {district.CaptainName}"));
        if (!string.IsNullOrWhiteSpace(district.Office.Address))
            _items.Add(BusinessPageTypography.Body($"办公地点：{district.Office.Address}"));
        if (!string.IsNullOrWhiteSpace(district.Office.Hours))
            _items.Add(BusinessPageTypography.Body($"服务时间：{district.Office.Hours}"));
        if (!string.IsNullOrWhiteSpace(district.Office.Contact))
            _items.Add(BusinessPageTypography.Body($"联系方式：{district.Office.Contact}"));

        _items.Add(BusinessPageTypography.Section("我的服务事项"));
        if (district.Work.Length == 0)
            _items.Add(BusinessPageTypography.Body("暂无服务事项。"));
        foreach (var work in district.Work)
            _items.Add(BusinessPageTypography.Body($"{work.Kind} · {work.Title} · {work.State}"));

        _items.Add(BusinessPageTypography.Section("提交服务事项"));
        var kind = new Picker { Title = "服务类型", FontSize = 14, ItemsSource = new[] { "咨询", "投诉" }, SelectedIndex = 0 };
        var title = new Entry { Placeholder = "事项名称", MaxLength = 200, FontSize = 14 };
        var detail = new Editor { Placeholder = "具体情况", MaxLength = 4000, MinimumHeightRequest = 90, FontSize = 14 };
        _items.Add(kind);
        _items.Add(title);
        _items.Add(detail);
        _items.Add(Action("提交给本小区团长", ct => Submit(district, kind, title, detail, ct), primary: true));
    }
}
