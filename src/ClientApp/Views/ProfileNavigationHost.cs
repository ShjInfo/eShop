using CommunityToolkit.Maui.Views;
using Microsoft.Maui.Controls.Shapes;

namespace eShop.ClientApp.Views;

internal sealed record ProfileNavigationSection(string Key, string Title, string Glyph, View Content, Expander Accordion = null);

// Keeps the original forms and scoped commerce controls alive when switching sections or resizing.
internal sealed class ProfileNavigationHost : ContentView
{
    private readonly Grid _root = new() { ColumnDefinitions = [new(238), new(GridLength.Star)] };
    private readonly Border _sidebar;
    private readonly VerticalStackLayout _sections = new() { Spacing = 12 };
    private readonly ScrollView _contentScroll = new();
    private readonly List<(ProfileNavigationSection Section, View Card, Expander Accordion, Button Button, Label Text, Label Icon)> _entries = [];
    private readonly SearchBar _search = new() { Placeholder = "搜索我的功能", FontSize = 12, HeightRequest = 40, AutomationId = "ProfileNavigationSearch" };
    private readonly Label _empty = new() { Text="没有匹配的功能，请换个关键词。",FontSize=13,Margin=20,IsVisible=false };
    private bool _wide;
    private bool _updating;
    private string _selected;

    public ProfileNavigationHost(string title, IReadOnlyList<ProfileNavigationSection> sections, View contextHeader = null)
    {
        _selected = sections.FirstOrDefault()?.Key;
        var menu = new VerticalStackLayout { Spacing = 4 };
        var caption = new Label { Text = title, FontSize = 11, Margin = new(12, 0, 0, 6), TextColor = Color.FromArgb("#839188") };
        var sidebarContent = new Grid { RowDefinitions = [new(GridLength.Auto), new(GridLength.Auto), new(GridLength.Star)], RowSpacing = 8 };
        sidebarContent.Add(caption, 0, 0); sidebarContent.Add(_search, 0, 1);
        sidebarContent.Add(new ScrollView { Content = menu }, 0, 2);
        _sidebar = new Border { Content = sidebarContent, Padding = new(12, 14), StrokeThickness = 1 };
        _sidebar.SetAppThemeColor(Border.BackgroundColorProperty, Color.FromArgb("#F8FAF9"), Color.FromArgb("#202825"));
        _sidebar.Stroke = new SolidColorBrush(Color.FromArgb("#E4EAE8"));
        _root.Add(_sidebar, 0, 0);
        var editor = new Grid { RowDefinitions = [new(GridLength.Auto), new(GridLength.Star)] };
        if (contextHeader is not null) editor.Add(contextHeader, 0, 0);
        _contentScroll.Content=_sections;
        editor.Add(_contentScroll, 0, 1);
        _root.Add(editor, 1, 0);
        foreach (var section in sections)
        {
            var accordion = section.Accordion;
            var customHeader = accordion is null;
            View card = section.Content;
            if (accordion is null)
            {
                accordion = new Expander { Header = Header(section.Title, section.Glyph), Content = card };
                card = new Border { Content = accordion, Padding = 12, StrokeThickness = 0, StrokeShape = new RoundRectangle { CornerRadius = 10 } };
                card.SetAppThemeColor(BackgroundColorProperty, Colors.White, Color.FromArgb("#26332C"));
            }
            accordion.IsExpanded = section.Key == _selected;
            accordion.AutomationId ??= "ProfileAccordion_" + section.Key;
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
            button.Clicked += (_, _) => Select(section.Key);
            void UpdateChevron()
            {
                if(customHeader && accordion.Header is Grid header && header.Children.LastOrDefault() is Label chevron)
                    chevron.Text=accordion.IsExpanded?"⌃":"⌄";
            }
            accordion.ExpandedChanged += (_, _) => { UpdateChevron(); if (!_updating && accordion.IsExpanded) { _selected = section.Key; ApplySelection(); } };
            UpdateChevron();
            menu.Add(row); _sections.Add(card);
            _entries.Add((section, card, accordion, button, text, icon));
        }
        _sections.Add(_empty);
        _search.TextChanged += (_, _) => Filter();
        Content = _root;
        SizeChanged += (_, _) => Resize();
        Resize(); ApplySelection();
    }

    private static View Header(string title, string glyph)
    {
        var row = new Grid { ColumnDefinitions = [new(GridLength.Auto), new(GridLength.Star), new(GridLength.Auto)], ColumnSpacing = 12, MinimumHeightRequest = 44, BackgroundColor = Colors.Transparent };
        row.Add(new Label { Text = glyph, FontFamily = "FontAwesome-Solid", FontSize = 17, TextColor = Color.FromArgb("#36755B"), VerticalTextAlignment = TextAlignment.Center }, 0, 0);
        row.Add(new Label { Text = title, FontSize = 16, FontAttributes = FontAttributes.Bold, VerticalTextAlignment = TextAlignment.Center }, 1, 0);
        row.Add(new Label { Text = "⌄", FontSize = 16, TextColor = Color.FromArgb("#839188"), VerticalTextAlignment = TextAlignment.Center }, 2, 0);
        return row;
    }
    internal void Select(string key)
    {
        if(!string.IsNullOrWhiteSpace(_search.Text))_search.Text="";
        _selected = key;
        var entry = _entries.First(row => row.Section.Key == key);
        entry.Accordion.IsExpanded = true;
        ApplySelection();
        if(!_wide)Dispatcher.DispatchDelayed(TimeSpan.FromMilliseconds(80),async()=>
            await _contentScroll.ScrollToAsync(entry.Card,ScrollToPosition.Start,false));
    }
    private void Resize()
    {
        _wide = Width >= 900;
        if(!_wide && !string.IsNullOrWhiteSpace(_search.Text))_search.Text="";
        _root.ColumnDefinitions[0].Width = _wide ? new GridLength(238) : new GridLength(0);
        _sidebar.IsVisible = _wide;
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
            foreach (var row in _entries)
            {
                var selected = row.Section.Key == _selected;
                ((View)row.Button.Parent).IsVisible = Matches(row.Section);
                row.Card.IsVisible = Matches(row.Section) && (!_wide || selected);
                row.Button.SetAppThemeColor(Button.BackgroundColorProperty, selected ? Color.FromArgb("#E3F0E9") : Colors.Transparent, selected ? Color.FromArgb("#314D3D") : Colors.Transparent);
                row.Text.SetAppThemeColor(Label.TextColorProperty, Color.FromArgb(selected ? "#176447" : "#344840"), Color.FromArgb(selected ? "#ABE0BA" : "#DCE9E2"));
                row.Icon.SetAppThemeColor(Label.TextColorProperty, Color.FromArgb("#75877D"), Color.FromArgb("#A0B4A7"));
                row.Text.FontAttributes = selected ? FontAttributes.Bold : FontAttributes.None;
                if (_wide && selected) row.Accordion.IsExpanded = true;
            }
        }
        finally { _updating = false; }
    }
}
