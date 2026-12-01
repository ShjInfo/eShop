using eShop.ClientApp.Services.Navigation;

namespace eShop.ClientApp.Views;

// Task navigation lives below the shared customer/shop header, independently of scrolling or loading.
internal static class TaskPageNavigation
{
    private static readonly BindableProperty StateProperty = BindableProperty.CreateAttached("State", typeof(State), typeof(TaskPageNavigation), null);
    private sealed record State(BackNavigationOperation Operation, Label Notice, Action Restore, Func<bool> IsFullscreen, Func<Task<bool>> MayLeave);

    internal static void Attach(ContentPage page, string caption = "返回", string fallback = "//Main/Profile", Func<Task<bool>> mayLeave = null, bool fullscreen = true, string title = null, Func<Task> fallbackAction = null, bool backIconOnly = false)
    {
        if (page.GetValue(StateProperty) is State) return;
        var content = page.Content; page.Content = null;
        page.Content = Wrap(page, content, caption, fallback, mayLeave: mayLeave, fullscreen: fullscreen, title: title, fallbackAction: fallbackAction, backIconOnly: backIconOnly);
    }

    internal static View Wrap(ContentPage page, View content, string caption = "返回", string fallback = "//Main/Profile",
        string automationId = "TaskPageBack", string titleId = "TaskPageTitle", Func<Task<bool>> mayLeave = null, bool fullscreen = true, string title = null, Func<Task> fallbackAction = null, bool backIconOnly = false, Func<View> headerAction = null)
    {
        var notice = BusinessPageTypography.Body(""); notice.IsVisible = false;
        var operation = new BackNavigationOperation(mayLeave ?? (() => Task.FromResult(true)), async () =>
        {
            TaskPageNavigation.Restore(page);
            // Do not pop a different page if navigation changed while a leave confirmation was open.
            if (page.Navigation.ModalStack.Contains(page))
            {
                if (page.Navigation.ModalStack.LastOrDefault() == page) await page.Navigation.PopModalAsync();
            }
            else if (page.Navigation.NavigationStack.Count > 1)
            {
                if (page.Navigation.NavigationStack.LastOrDefault() == page) await page.Navigation.PopAsync();
            }
            else if (Shell.Current is { } shell && shell.CurrentPage == page)
            { if (fallbackAction is not null) await fallbackAction(); else await shell.GoToAsync(fallback); }
        });
        var back = CreateButton(page, caption, automationId, backIconOnly);
        var row = new Grid { ColumnSpacing = headerAction is null ? 12 : 8, ColumnDefinitions = { new ColumnDefinition(GridLength.Auto), new ColumnDefinition(GridLength.Star), new ColumnDefinition(GridLength.Auto), new ColumnDefinition(GridLength.Auto) } };
        row.Add(back);
        var heading = BusinessPageTypography.Title(string.IsNullOrWhiteSpace(page.Title) ? title : page.Title, titleId); heading.VerticalOptions = LayoutOptions.Center;
        page.PropertyChanged += (_, args) => { if (args.PropertyName == nameof(Page.Title)) heading.Text = string.IsNullOrWhiteSpace(page.Title) ? title : page.Title; };
        row.Add(heading, 1);
        if (headerAction is not null) row.Add(headerAction(), 2);
        var header = new VerticalStackLayout { Padding = new Thickness(16, 8), Spacing = 4, Children = { row, notice } };
        var surface = new Grid { RowDefinitions = { new RowDefinition(GridLength.Auto), new RowDefinition(GridLength.Star) } };
        surface.Add(header);
        if (content is not null) surface.Add(content, 0, 1);
        bool focused = false, navVisible = true, tabsVisible = true, navigationBarVisible = true;
        var restore = PageChromeButton.Create(false, "TaskPageRestore");
        var restoreBar = new Grid { Padding = new Thickness(8, 0), IsVisible = false,
            ColumnDefinitions = { new ColumnDefinition(GridLength.Auto), new ColumnDefinition(GridLength.Star), new ColumnDefinition(GridLength.Auto), new ColumnDefinition(GridLength.Auto) } };
        restoreBar.Add(CreateButton(page, caption, "TaskPageFullscreenBack", backIconOnly));
        if (headerAction is not null) restoreBar.Add(headerAction(), 2);
        restoreBar.Add(restore, 3); surface.Add(restoreBar);
        void Restore()
        {
            if (!focused) return;
            focused = false; restoreBar.IsVisible = false; header.IsVisible = true;
            Shell.SetNavBarIsVisible(page, navVisible); Shell.SetTabBarIsVisible(page, tabsVisible);
            NavigationPage.SetHasNavigationBar(page, navigationBarVisible); PageContextHeader.SetCollapsed(page, false);
        }
        var expand = PageChromeButton.Create(true, "TaskPageFullscreen"); expand.IsVisible = fullscreen;
        expand.Clicked += (_, _) =>
        {
            if (focused) return;
            navVisible = Shell.GetNavBarIsVisible(page); tabsVisible = Shell.GetTabBarIsVisible(page);
            navigationBarVisible = NavigationPage.GetHasNavigationBar(page);
            PageContextHeader.SetCollapsed(page, true); focused = true;
            Shell.SetNavBarIsVisible(page, false); Shell.SetTabBarIsVisible(page, false); NavigationPage.SetHasNavigationBar(page, false);
            header.IsVisible = false; restoreBar.IsVisible = true;
        };
        restore.Clicked += (_, _) => Restore(); row.Add(expand, 3);
        page.Disappearing += (_, _) => Restore();
        page.Appearing += (_, _) =>
        {
            // The fixed task header already owns back navigation and its title.
            if (page.Parent is NavigationPage) NavigationPage.SetHasNavigationBar(page, false);
        };
        page.SetValue(StateProperty, new State(operation, notice, Restore, () => focused, mayLeave ?? (() => Task.FromResult(true))));
        return surface;
    }

    internal static Button CreateButton(ContentPage page, string caption, string automationId = null, bool iconOnly = false)
    {
        var back = new Button { Text = "‹ " + caption, AutomationId = automationId, FontSize = 14, MinimumHeightRequest = 44,
            Padding = new Thickness(12, 8), CornerRadius = 9, BackgroundColor = Color.FromArgb("#EDF4F1"), TextColor = Color.FromArgb("#245B50") };
        if (iconOnly)
        {
            back.Text = "‹"; back.FontSize = 22; back.WidthRequest = 44;
            back.Padding = 0; back.CornerRadius = 0; back.BackgroundColor = Colors.Transparent;
            ToolTipProperties.SetText(back, caption);
        }
        SemanticProperties.SetDescription(back, caption == "返回" ? "返回上一页" : caption);
        back.Clicked += async (_, _) =>
        {
            if (!back.IsEnabled) return; back.IsEnabled = false;
            try { await ReturnAsync(page); }
            finally { back.IsEnabled = true; }
        };
        return back;
    }

    internal static async Task ReturnAsync(ContentPage page)
    {
        if (page.GetValue(StateProperty) is not State state) return;
        state.Notice.IsVisible = false;
        try { await state.Operation.ExecuteAsync(); }
        catch (Exception error)
        { state.Notice.Text = error is InvalidOperationException ? error.Message : "暂时无法返回，请重试；当前页面已保留。"; state.Notice.IsVisible = true; }
    }

    internal static bool HandleSystemBack(ContentPage page)
    {
        if (page.GetValue(StateProperty) is not State state) return false;
        if (state.IsFullscreen()) state.Restore();
        else page.Dispatcher.Dispatch(async () => await ReturnAsync(page));
        return true;
    }

    internal static Task<bool> MayLeaveAsync(ContentPage page) => page.GetValue(StateProperty) is State state ? state.MayLeave() : Task.FromResult(true);
    internal static void Restore(ContentPage page) { if (page.GetValue(StateProperty) is State state) state.Restore(); }
}
