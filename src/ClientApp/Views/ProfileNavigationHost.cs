using CommunityToolkit.Maui.Views;
using Microsoft.Maui.Controls.Shapes;

namespace eShop.ClientApp.Views;

internal sealed record ProfileNavigationSection(string Key, string Title, string Glyph, View Content, Expander Accordion = null, bool Collapsible = true, bool Fill = false);

// Keeps the original forms and scoped commerce controls alive when switching sections or resizing.
internal sealed class ProfileNavigationHost : ContentView
{
    private readonly Grid _root = new() { ColumnDefinitions = [new(238), new(GridLength.Star)] };
    private readonly Border _sidebar;
    private readonly Label _sidebarCaption;
    private readonly Button _sidebarToggle = new()
    {
        Text = "☰", WidthRequest = 40, HeightRequest = 40, Padding = 0, FontSize = 16,
        BackgroundColor = Colors.Transparent, BorderWidth = 1, CornerRadius = 8,
        HorizontalOptions = LayoutOptions.Start, VerticalOptions = LayoutOptions.Center, AutomationId = "ProfileNavigationToggle"
    };
    private readonly bool _hasSidebarToggle = DeviceInfo.Platform == DevicePlatform.WinUI
        || DeviceInfo.Platform == DevicePlatform.Android;
    private bool _sidebarCollapsed = DeviceInfo.Platform == DevicePlatform.Android;
    private readonly VerticalStackLayout _sections = new() { Spacing = 12 };
    private readonly ScrollView _contentScroll = new();
    private readonly List<(ProfileNavigationSection Section, View Card, Expander Accordion, Button Button, Label Text, Label Icon)> _entries = [];
    private readonly SearchBar _search = new() { Placeholder = "搜索我的功能", FontSize = 12, HeightRequest = 40, AutomationId = "ProfileNavigationSearch" };
    private readonly Picker _sectionPicker = new() { Title = "我的功能", FontSize = 14, MinimumHeightRequest = 44, Margin = new Thickness(12, 0), AutomationId = "ProfileSectionPicker" };
    private readonly Label _empty = new() { Text="没有匹配的功能，请换个关键词。",FontSize=13,Margin=20,IsVisible=false };
    private bool _wide;
    private bool _updating;
    private string _selected;
    private string _pendingScrollKey;
    private bool _scrollQueued;
    private string _appliedSelection;
    internal string SelectedSection => _selected;
    internal event Action SelectionChanged;

    public ProfileNavigationHost(string title, IReadOnlyList<ProfileNavigationSection> sections, View contextHeader = null)
    {
        _selected = sections.FirstOrDefault()?.Key;
        var menu = new VerticalStackLayout { Spacing = 4 };
        _sidebarCaption = new Label { Text = title, FontSize = 11, Margin = new(12, 0, 0, 6), TextColor = Color.FromArgb("#839188") };
        var sidebarContent = new Grid { RowDefinitions = [new(GridLength.Auto), new(GridLength.Auto), new(GridLength.Star)], RowSpacing = 8 };
        if (_hasSidebarToggle)
        {
            var resources = Application.Current.Resources;
            _sidebarToggle.BorderColor = (Color)resources["SeparatorLineColor"];
            _sidebarToggle.SetAppThemeColor(Button.TextColorProperty,
                (Color)resources["LightFontColor"], (Color)resources["DarkFontColor"]);
            var heading = new Grid { ColumnDefinitions = [new(GridLength.Auto), new(GridLength.Star)] };
            _sidebarCaption.VerticalOptions = LayoutOptions.Center;
            _sidebarCaption.Margin = new(8, 0);
            _sidebarToggle.Clicked += (_, _) =>
            {
                _sidebarCollapsed = !_sidebarCollapsed;
                if (_sidebarCollapsed && !string.IsNullOrWhiteSpace(_search.Text)) _search.Text = "";
                Resize();
            };
            heading.Add(_sidebarToggle);
            heading.Add(_sidebarCaption, 1);
            sidebarContent.Add(heading);
        }
        else
            sidebarContent.Add(_sidebarCaption);
        sidebarContent.Add(_search, 0, 1);
        sidebarContent.Add(new ScrollView { Content = menu }, 0, 2);
        _sidebar = new Border { Content = sidebarContent, Padding = new(12, 14), StrokeThickness = 1 };
        _sidebar.SetAppThemeColor(Border.BackgroundColorProperty, Color.FromArgb("#F8FAF9"), Color.FromArgb("#202825"));
        _sidebar.Stroke = new SolidColorBrush(Color.FromArgb("#E4EAE8"));
        _root.Add(_sidebar, 0, 0);
        var editor = new Grid { RowDefinitions = [new(GridLength.Auto), new(GridLength.Auto), new(GridLength.Star)] };
        if (contextHeader is not null) editor.Add(contextHeader, 0, 0);
        _sectionPicker.ItemsSource = sections.Select(section => section.Title).ToArray();
        _sectionPicker.SelectedIndex = 0;
        _sectionPicker.SelectedIndexChanged += (_, _) =>
        {
            if (!_updating && _sectionPicker.SelectedIndex >= 0) Select(sections[_sectionPicker.SelectedIndex].Key);
        };
        editor.Add(_sectionPicker, 0, 1);
        _contentScroll.Content=_sections;
        editor.Add(_contentScroll, 0, 2);
        _root.Add(editor, 1, 0);
        foreach (var section in sections)
        {
            var accordion = section.Accordion;
            var customHeader = accordion is null;
            View card = section.Content;
            if (accordion is null && !section.Fill)
            {
                View sectionBody;
                if (section.Collapsible)
                {
                    accordion = new Expander { Header = Header(section.Title, section.Glyph), Content = card };
                    sectionBody = accordion;
                }
                else sectionBody = new VerticalStackLayout { Spacing = 0, Children = { Header(section.Title, section.Glyph, false), card } };
                card = new Border { Content = sectionBody, Padding = 12, StrokeThickness = 0, StrokeShape = new RoundRectangle { CornerRadius = 10 } };
                card.SetAppThemeColor(BackgroundColorProperty, Colors.White, Color.FromArgb("#26332C"));
            }
            if (accordion is not null)
            {
                accordion.IsExpanded = section.Key == _selected;
                accordion.AutomationId ??= "ProfileAccordion_" + section.Key;
            }
            var row = new Grid { Margin = new(0, 2), MinimumHeightRequest = 44 };
            var button = new Button { Style = new Style(typeof(Button)), BackgroundColor = Colors.Transparent, BorderWidth = 0, CornerRadius = 10, Padding = 0,
                MinimumHeightRequest = 44, AutomationId = "ProfileNav_" + section.Key };
            SemanticProperties.SetDescription(button, section.Title);
            ToolTipProperties.SetText(button, section.Title);
            var content = new Grid { ColumnDefinitions = [new(GridLength.Auto), new(GridLength.Star)], Padding = new(14, 0), InputTransparent = true, ColumnSpacing = 12 };
            var icon = new Label { Text = section.Glyph, FontFamily = "FontAwesome-Solid", FontSize = 15, WidthRequest = 18, VerticalTextAlignment = TextAlignment.Center };
            var text = new Label { Text = section.Title, FontSize = 14, VerticalTextAlignment = TextAlignment.Center, MaxLines = 1, LineBreakMode = LineBreakMode.TailTruncation };
            content.Add(icon, 0, 0); content.Add(text, 1, 0);
            var hover = new Border { BackgroundColor = Color.FromArgb("#166048"), Opacity = 0, InputTransparent = true, StrokeThickness = 0, StrokeShape = new RoundRectangle { CornerRadius = 10 } };
            row.Add(button); row.Add(hover); row.Add(content);
            var pointer = new PointerGestureRecognizer();
            pointer.PointerEntered += (_, _) => hover.Opacity = 0.06;
            pointer.PointerExited += (_, _) => hover.Opacity = 0;
            row.GestureRecognizers.Add(pointer);
            button.Clicked += (_, _) =>
            {
                Select(section.Key);
                if (_hasSidebarToggle && !_wide && !_sidebarCollapsed)
                {
                    _sidebarCollapsed = true;
                    Resize();
                }
            };
            void UpdateChevron()
            {
                if(customHeader && accordion?.Header is Grid header && header.Children.LastOrDefault() is Label chevron)
                    chevron.Text=accordion.IsExpanded?"⌃":"⌄";
            }
            if (accordion is not null)
                accordion.ExpandedChanged += (_, _) => { UpdateChevron(); if (!_updating && accordion.IsExpanded) { _selected = section.Key; ApplySelection(); } };
            UpdateChevron();
            menu.Add(row);
            if (section.Fill) editor.Add(card, 0, 2);
            else _sections.Add(card);
            _entries.Add((section, card, accordion, button, text, icon));
        }
        _sections.Add(_empty);
        _search.TextChanged += (_, _) => Filter();
        Content = _root;
        SizeChanged += (_, _) => Resize();
        Loaded += (_, _) => QueueSectionScroll();
        _sections.SizeChanged += (_, _) => QueueSectionScroll();
        _contentScroll.SizeChanged += (_, _) => QueueSectionScroll();
        Resize(); ApplySelection();
    }

    private static View Header(string title, string glyph, bool collapsible = true)
    {
        var row = new Grid { ColumnDefinitions = [new(GridLength.Auto), new(GridLength.Star), new(GridLength.Auto)], ColumnSpacing = 12, MinimumHeightRequest = 44, BackgroundColor = Colors.Transparent };
        row.Add(new Label { Text = glyph, FontFamily = "FontAwesome-Solid", FontSize = 17, TextColor = Color.FromArgb("#36755B"), VerticalTextAlignment = TextAlignment.Center }, 0, 0);
        row.Add(new Label { Text = title, FontSize = 16, FontAttributes = FontAttributes.Bold, VerticalTextAlignment = TextAlignment.Center }, 1, 0);
        if (collapsible) row.Add(new Label { Text = "⌄", FontSize = 16, TextColor = Color.FromArgb("#839188"), VerticalTextAlignment = TextAlignment.Center }, 2, 0);
        return row;
    }
    internal void Select(string key)
    {
        if(!string.IsNullOrWhiteSpace(_search.Text))_search.Text="";
        _selected = key;
        var entry = _entries.First(row => row.Section.Key == key);
        if (entry.Accordion is not null) entry.Accordion.IsExpanded = true;
        ApplySelection();
        _pendingScrollKey = !entry.Section.Fill && (!_wide || key == "cart") ? key : null;
        QueueSectionScroll();
    }
    private void QueueSectionScroll()
    {
        if (_pendingScrollKey is null || _scrollQueued) return;
        _scrollQueued = true;
        Dispatcher.DispatchDelayed(TimeSpan.FromMilliseconds(80), async () =>
        {
            _scrollQueued = false;
            var key = _pendingScrollKey;
            if (key is null || _contentScroll.Handler is null || _contentScroll.Height <= 0) return;
            var card = _entries.First(row => row.Section.Key == key).Card;
            if (card is null || !card.IsVisible || card.Height <= 0) return;
            // Android needs the measured content offset; a query can arrive before the page is laid out.
            var offset = Math.Clamp(card.Y + _sections.Y, 0, Math.Max(0, _sections.Height - _contentScroll.Height));
            await _contentScroll.ScrollToAsync(0, offset, false);
            if (_pendingScrollKey == key && Math.Abs(_contentScroll.ScrollY - offset) < 1)
                _pendingScrollKey = null;
        });
    }
    private void Resize()
    {
        _wide = Width >= 900;
        var hasSidebar = _wide || _hasSidebarToggle;
        var overlay = !_wide && _hasSidebarToggle && !_sidebarCollapsed;
        _root.ColumnDefinitions[0].Width = new GridLength(!hasSidebar ? 0 : _sidebarCollapsed || overlay ? 56 : 238);
        _sidebar.IsVisible = hasSidebar;
        Grid.SetColumnSpan(_sidebar, overlay ? 2 : 1);
        _sidebar.ZIndex = overlay ? 5 : 0;
        _sidebar.HorizontalOptions = overlay ? LayoutOptions.Start : LayoutOptions.Fill;
        _sidebar.WidthRequest = overlay ? Math.Min(238, Math.Max(160, Width * .78)) : -1;
        _sidebar.Padding = _sidebarCollapsed ? new Thickness(6, 14) : new Thickness(12, 14);
        _search.IsVisible = !_sidebarCollapsed;
        _sidebarCaption.IsVisible = !_sidebarCollapsed;
        var toggleLabel = _sidebarCollapsed ? "展开我的导航" : "折叠我的导航";
        SemanticProperties.SetDescription(_sidebarToggle, toggleLabel);
        ToolTipProperties.SetText(_sidebarToggle, toggleLabel);
        foreach (var row in _entries)
        {
            row.Text.IsVisible = !_sidebarCollapsed;
            if (row.Icon.Parent is Grid iconRow)
                iconRow.Padding = _sidebarCollapsed ? new Thickness(11, 0) : new Thickness(14, 0);
        }
        _sectionPicker.IsVisible = !hasSidebar;
        _sections.Margin = _wide ? new Thickness(20, 16) : new Thickness(8);
        if (_wide && _entries.FirstOrDefault(row => row.Section.Key == _selected).Accordion is {} accordion) accordion.IsExpanded = true;
        ApplySelection();
    }
    private bool Matches(ProfileNavigationSection section) => string.IsNullOrWhiteSpace(_search.Text) || section.Title.Contains(_search.Text.Trim(), StringComparison.CurrentCultureIgnoreCase);
    private void Filter()
    {
        if (!_entries.Any(row => row.Section.Key == _selected && Matches(row.Section)))
            _selected = _entries.FirstOrDefault(row => Matches(row.Section)).Section?.Key;
        ApplySelection();
    }
    private void ApplySelection()
    {
        if (_updating) return;
        _updating = true;
        try
        {
            _empty.IsVisible=!_entries.Any(row=>Matches(row.Section));
            _contentScroll.IsVisible = !_entries.Any(row => row.Section.Fill && row.Section.Key == _selected && Matches(row.Section));
            foreach (var row in _entries)
            {
                var selected = row.Section.Key == _selected;
                ((View)row.Button.Parent).IsVisible = Matches(row.Section);
                if (row.Card is not null) row.Card.IsVisible = Matches(row.Section) && selected;
                row.Button.SetAppThemeColor(Button.BackgroundColorProperty, selected ? Color.FromArgb("#E3F0E9") : Colors.Transparent, selected ? Color.FromArgb("#314D3D") : Colors.Transparent);
                row.Text.SetAppThemeColor(Label.TextColorProperty, Color.FromArgb(selected ? "#176447" : "#344840"), Color.FromArgb(selected ? "#ABE0BA" : "#DCE9E2"));
                row.Icon.SetAppThemeColor(Label.TextColorProperty, Color.FromArgb("#75877D"), Color.FromArgb("#A0B4A7"));
                row.Text.FontAttributes = selected ? FontAttributes.Bold : FontAttributes.None;
                if (selected)
                {
                    _sectionPicker.SelectedIndex = _entries.IndexOf(row);
                    if (row.Accordion is not null) row.Accordion.IsExpanded = true;
                }
            }
        }
        finally { _updating = false; }
        if (_appliedSelection == _selected) return;
        _appliedSelection = _selected;
        SelectionChanged?.Invoke();
    }
}
