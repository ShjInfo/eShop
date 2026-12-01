using eShop.ClientApp.Views;
using Microsoft.Maui.Controls;

namespace ClientApp.UnitTests.Views;

[TestClass]
public class PageContextHeaderTests
{
    [TestMethod]
    public void LoginAndRegistrationDoNotEvenCreateTheDefaultHeader()
    {
        // Type-only exclusions must run before reading or changing page state.
        foreach(var type in new[]{typeof(LoginView),typeof(RegistrationView)})
        {
            var page=(ContentPage)System.Runtime.CompilerServices.RuntimeHelpers.GetUninitializedObject(type);
            Assert.IsFalse(PageContextHeader.Ensure(page,()=>throw new InvalidOperationException("登录／注册须保持原样")));
        }
    }
    [TestMethod]
    public void TaskTitleCannotReplaceCustomerContextAndTabStateIsPreserved()
    {
        var page=new ContentPage {Title="购物车",Content=new Grid()};
        Shell.SetTitleView(page,new Label{Text="购物车"});
        Shell.SetNavBarIsVisible(page,false);Shell.SetTabBarIsVisible(page,false);
        var header=new Label{Text="街商汇 · 客户"};
        Assert.IsTrue(PageContextHeader.Ensure(page,()=>header,modal:false));
        Assert.AreSame(header,Shell.GetTitleView(page));Assert.IsTrue(Shell.GetNavBarIsVisible(page));
        Assert.IsFalse(Shell.GetBackButtonBehavior(page).IsVisible);
        Assert.IsFalse(Shell.GetTabBarIsVisible(page));Assert.AreEqual("购物车",page.Title);
        PageContextHeader.Ensure(page,()=>throw new InvalidOperationException("不应重建顶栏"),modal:false);
        Assert.AreSame(header,Shell.GetTitleView(page));
    }
    [TestMethod]
    public void FullScreenModalReceivesOneInlineHeaderAndRetainsItsBusinessSurface()
    {
        var body=new Grid();var page=new ContentPage {Content=body};var header=new Label{Text="店铺 A"};
        PageContextHeader.Ensure(page,()=>header,modal:true);
        var surface=(Grid)page.Content;
        Assert.HasCount(2,surface.Children);Assert.AreSame(body,PageContextHeader.Body(page));
        Assert.AreEqual(1,Grid.GetRow(body));Assert.IsFalse(Shell.GetNavBarIsVisible(page));
        PageContextHeader.Ensure(page,()=>throw new InvalidOperationException("不应重复插入"),modal:true);
        Assert.AreSame(surface,page.Content);Assert.HasCount(2,surface.Children);
        var overlay=new Label{Text="业务弹层"};((Grid)PageContextHeader.Body(page)).Add(overlay);
        Assert.AreSame(body,overlay.Parent);
    }
    [TestMethod]
    public void FixedShopAndCollapsedWorkspaceAreNeverReplacedOrExpanded()
    {
        var page=new ContentPage();var fixedHeader=new Label{Text="原店铺 A"};
        Shell.SetTitleView(page,fixedHeader);Shell.SetNavBarIsVisible(page,false);
        PageContextHeader.SetCustom(page);
        Assert.IsFalse(PageContextHeader.Ensure(page,()=>throw new InvalidOperationException("不能切换为其他店")));
        Assert.AreSame(fixedHeader,Shell.GetTitleView(page));Assert.IsFalse(Shell.GetNavBarIsVisible(page));
        var collapsed=new ContentPage();Shell.SetNavBarIsVisible(collapsed,false);
        PageContextHeader.SetCollapsed(collapsed,true);
        Assert.IsFalse(PageContextHeader.Ensure(collapsed,()=>throw new InvalidOperationException("不能展开")));
        Assert.IsFalse(Shell.GetNavBarIsVisible(collapsed));
        PageContextHeader.SetCollapsed(collapsed,false);
        Assert.IsTrue(PageContextHeader.Ensure(collapsed,()=>new Label{Text="店铺"},modal:false));
        Assert.IsTrue(Shell.GetNavBarIsVisible(collapsed));
    }
}
