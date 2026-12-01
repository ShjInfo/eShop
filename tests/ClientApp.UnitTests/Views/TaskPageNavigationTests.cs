using eShop.ClientApp.Services.Navigation;
using eShop.ClientApp.Views;
using Microsoft.Maui.Controls;

namespace ClientApp.UnitTests.Views;

[TestClass, DoNotParallelize]
public sealed class TaskPageNavigationTests
{
    [TestMethod]
    public async Task CancelledLeaveNeverNavigatesAndCanBeRetried()
    {
        bool allow = false; int navigated = 0;
        var operation = new BackNavigationOperation(() => Task.FromResult(allow), () => { navigated++; return Task.CompletedTask; });
        Assert.IsFalse(await operation.ExecuteAsync()); Assert.AreEqual(0, navigated);
        allow = true; Assert.IsTrue(await operation.ExecuteAsync()); Assert.AreEqual(1, navigated);
    }

    [TestMethod]
    public async Task DoubleClickDuringConfirmationDoesNotPopTwoPages()
    {
        var answer = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously); int checks = 0, navigated = 0;
        var operation = new BackNavigationOperation(() => { checks++; return answer.Task; }, () => { navigated++; return Task.CompletedTask; });
        var first = operation.ExecuteAsync();
        Assert.IsFalse(await operation.ExecuteAsync()); Assert.AreEqual(1, checks);
        answer.SetResult(true); Assert.IsTrue(await first); Assert.AreEqual(1, navigated);
    }

    [TestMethod]
    public async Task NavigationFailureReleasesTheOperationForRetry()
    {
        bool fail = true; int navigated = 0;
        var operation = new BackNavigationOperation(() => Task.FromResult(true), () =>
        { if (fail) throw new InvalidOperationException("test failure"); navigated++; return Task.CompletedTask; });
        await Assert.ThrowsExactlyAsync<InvalidOperationException>(() => operation.ExecuteAsync());
        fail = false; Assert.IsTrue(await operation.ExecuteAsync()); Assert.AreEqual(1, navigated);
    }

    private static IEnumerable<VisualElement> Walk(VisualElement view)
    {
        yield return view;
        if (view is Layout layout) foreach (var child in layout.Children.OfType<VisualElement>()) foreach (var nested in Walk(child)) yield return nested;
    }

    [TestMethod]
    public void FullscreenRoundTripPreservesInputAndOriginalChromeVisibility()
    {
        var input = new Entry { Text = "保留尚未保存的录入" };
        var body = new Grid { Children = { input } }; var page = new ContentPage { Title = "测试表单", Content = body };
        Shell.SetNavBarIsVisible(page, true); Shell.SetTabBarIsVisible(page, false);
        TaskPageNavigation.Attach(page); var surface = (Grid)page.Content;
        TaskPageNavigation.Attach(page); Assert.AreSame(surface, page.Content);
        var enter = Walk(surface).OfType<Button>().Single(x => x.AutomationId == "TaskPageFullscreen");
        ((IButtonController)enter).SendClicked();
        Assert.IsFalse(Shell.GetNavBarIsVisible(page)); Assert.IsFalse(Shell.GetTabBarIsVisible(page));
        Assert.AreSame(body, input.Parent); Assert.AreSame(surface, body.Parent); Assert.AreEqual("保留尚未保存的录入", input.Text);
        Assert.IsTrue(Walk(surface).OfType<Button>().Single(x => x.AutomationId == "TaskPageRestore").Parent is Grid { IsVisible: true });
        Assert.IsTrue(TaskPageNavigation.HandleSystemBack(page));
        Assert.IsTrue(Shell.GetNavBarIsVisible(page)); Assert.IsFalse(Shell.GetTabBarIsVisible(page));
        Assert.AreEqual("保留尚未保存的录入", input.Text); Assert.AreSame(body, input.Parent);
        page.Title = "新标题"; Assert.AreEqual("新标题", Walk(surface).OfType<Label>().Single(x => x.AutomationId == "TaskPageTitle").Text);
    }

    [TestMethod]
    public void LeaveCleanupRestoresTheExactChromeSnapshot()
    {
        var page = new ContentPage { Title = "子页", Content = new Grid() };
        Shell.SetNavBarIsVisible(page, true); Shell.SetTabBarIsVisible(page, true);
        TaskPageNavigation.Attach(page);
        ((IButtonController)Walk((Grid)page.Content).OfType<Button>().Single(x => x.AutomationId == "TaskPageFullscreen")).SendClicked();
        TaskPageNavigation.Restore(page);
        Assert.IsTrue(Shell.GetNavBarIsVisible(page)); Assert.IsTrue(Shell.GetTabBarIsVisible(page));
    }

    [TestMethod]
    public void PageCommandsRemainAvailableDuringFullscreenAndRestore()
    {
        int invoked = 0;
        var commands = new List<Button>(); var page = new ContentPage { Title = "小账本" };
        var surface = (Grid)TaskPageNavigation.Wrap(page, new Grid(), headerAction: () =>
        {
            var button = new Button { Text = "⋮" }; button.Clicked += (_, _) => invoked++;
            commands.Add(button); return button;
        });
        Assert.HasCount(2, commands);
        ((IButtonController)commands[0]).SendClicked();
        ((IButtonController)Walk(surface).OfType<Button>().Single(x => x.AutomationId == "TaskPageFullscreen")).SendClicked();
        Assert.IsTrue(((Grid)commands[1].Parent).IsVisible);
        ((IButtonController)commands[1]).SendClicked();
        Assert.IsTrue(TaskPageNavigation.HandleSystemBack(page));
        Assert.IsFalse(((Grid)commands[1].Parent).IsVisible);
        Assert.IsTrue(((VerticalStackLayout)commands[0].Parent.Parent).IsVisible);
        Assert.AreEqual(2, invoked);
    }

    [TestMethod]
    public void MissingLocalizedTitleHasAReadableFallbackAndStillUpdates()
    {
        var page = new ContentPage { Content = new Grid() }; TaskPageNavigation.Attach(page, title:"设置");
        var heading = Walk((Grid)page.Content).OfType<Label>().Single(x=>x.AutomationId=="TaskPageTitle");
        Assert.AreEqual("设置", heading.Text); page.Title="Settings"; Assert.AreEqual("Settings", heading.Text);
    }

    [TestMethod]
    public void AuthenticationLayoutHasCancelWithoutFullscreenAndUsesThePosArrowStyle()
    {
        var form = new Grid(); var page = new ContentPage { Title="登录", Content=form };
        TaskPageNavigation.Attach(page, "取消登录", fullscreen:false);
        var buttons = Walk((Grid)page.Content).OfType<Button>().ToArray();
        Assert.AreEqual("‹ 取消登录", buttons.Single(x=>x.AutomationId=="TaskPageBack").Text);
        Assert.IsFalse(buttons.Single(x=>x.AutomationId=="TaskPageFullscreen").IsVisible);
        var task = PageChromeButton.Create(true,"task"); var pos = PageChromeButton.Create(true,"pos");
        Assert.AreEqual("▲",task.Text); Assert.AreEqual(pos.HeightRequest,task.HeightRequest); Assert.AreEqual(pos.BackgroundColor,task.BackgroundColor);
        Assert.AreEqual("▼",PageChromeButton.Create(false,"restore").Text); Assert.AreSame(form,((Grid)page.Content).Children[1]);
    }

    [TestMethod]
    public async Task FailedDraftSaveKeepsInputAndFullscreenEscapeAvailable()
    {
        var input = new Entry { Text="未保存草稿" }; var body = new Grid { Children={input} };
        var page = new ContentPage { Title="测试草稿", Content=body };
        TaskPageNavigation.Attach(page, mayLeave:()=>throw new IOException("test storage unavailable"));
        ((IButtonController)Walk((Grid)page.Content).OfType<Button>().Single(x=>x.AutomationId=="TaskPageFullscreen")).SendClicked();
        await TaskPageNavigation.ReturnAsync(page);
        Assert.AreEqual("未保存草稿", input.Text); Assert.AreSame(body,input.Parent);
        Assert.IsTrue(Walk((Grid)page.Content).OfType<Button>().Single(x=>x.AutomationId=="TaskPageRestore").Parent is Grid {IsVisible:true});
        Assert.IsFalse(Shell.GetNavBarIsVisible(page)); TaskPageNavigation.Restore(page);
    }
}
