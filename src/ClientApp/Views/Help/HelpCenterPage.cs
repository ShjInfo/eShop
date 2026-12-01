#nullable enable
using eShop.ClientApp.Services.Help;

namespace eShop.ClientApp.Views.Help;

public sealed class HelpCenterPage : ContentPage, IQueryAttributable
{
    protected override bool OnBackButtonPressed() => TaskPageNavigation.HandleSystemBack(this) || base.OnBackButtonPressed();
    public const string Route = "ShopHelpCenter";
    internal const string ContextParameter = "helpContext";
    private readonly HelpService _service;
    private readonly HelpSheet _sheet;
    private readonly SearchBar _search = new() { Placeholder = "搜索术语或帮助", AutomationId = "HelpCenterSearch" };
    private readonly Picker _category = new() { ItemsSource = new[] { "页面帮助", "财务术语", "任务向导" }, SelectedIndex = 0, AutomationId = "HelpCenterCategory" };
    private readonly VerticalStackLayout _results = new() { Spacing = 8 };
    private readonly VerticalStackLayout _checklist = new();
    private readonly Label _scope = new();
    private readonly VerticalStackLayout _content = new() { Padding = 16, Spacing = 10 };
    private HelpContext _context = HelpContext.Unselected;

    public HelpCenterPage(HelpService service)
    {
        Title = "帮助中心";
        _service = service;
        _sheet = new HelpSheet(service);
        _search.TextChanged += (_, _) => Render();
        _category.SelectedIndexChanged += (_, _) => Render();
        _content.Children.Add(_scope);
        _content.Children.Add(_search);
        _content.Children.Add(_category);
        _content.Children.Add(_results);
        _content.Children.Add(_checklist);
        Content = new Grid { Children = { new ScrollView { Content = _content }, _sheet } };
        TaskPageNavigation.Attach(this, "返回业务页面", "//Main/ShopOperations");
    }

    public void ApplyQueryAttributes(IDictionary<string, object> query)
    {
        _context = query.TryGetValue(ContextParameter, out var value) && value is HelpContext { Role: not null } context
            ? context with { ErrorCode = null }
            : HelpContext.Unselected;
        _sheet.Close();
        _search.Text = "";
        _category.SelectedIndex = 0;
        Render();
    }

    protected override void OnAppearing()
    {
        base.OnAppearing();
        Render();
    }

    protected override void OnDisappearing()
    {
        _sheet.Close();
        _checklist.Children.Clear();
        base.OnDisappearing();
    }

    private void Render()
    {
        _results.Children.Clear();
        _checklist.Children.Clear();
        if (Shell.Current is not AppShell { IsShopAdmin: true } and not AppShell { IsPlatformAdmin: true })
        {
            _scope.Text = "请从管理端打开帮助中心。";
            _search.IsVisible = _category.IsVisible = false;
            return;
        }
        _search.IsVisible = _category.IsVisible = true;
        _scope.Text = _context.IsCatalog
            ? "离线帮助 · 全量目录。内容供查阅，实际操作以所选店铺的功能和角色权限为准。"
            : $"离线帮助 · 当前角色：{_context.Role}";
        var category = (HelpCategory)_category.SelectedIndex;
        var topics = _service.Search(_context, category, _search.Text);
        if (topics.Length == 0)
            _results.Children.Add(new Label { Text = "没有符合条件的内容。换个关键词，或从已启用的财务页面进入。" });
        foreach (var topic in topics)
        {
            if (category == HelpCategory.Guides)
            {
                var guide = new Button { Text = topic.Title, MinimumHeightRequest = 44, HorizontalOptions = LayoutOptions.Start,
                    AutomationId = "HelpGuide_" + topic.Key };
                HelpButton.ApplyColors(guide);
                guide.Clicked += (_, _) =>
                {
                    _checklist.Children.Clear();
                    _checklist.Children.Add(new HelpChecklist(topic));
                };
                _results.Children.Add(guide);
            }
            else
                _results.Children.Add(new HelpButton(_sheet, _service, () => _context, topic.Key, topic.Title,
                    automationId: "HelpTopic_" + topic.Key));
        }
    }
}
