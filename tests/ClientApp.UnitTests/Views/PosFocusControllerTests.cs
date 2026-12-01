using eShop.ClientApp.Views;
using Microsoft.Maui;
using Microsoft.Maui.Controls;

namespace ClientApp.UnitTests.Views;

[TestClass]
public class PosFocusControllerTests
{
    [TestMethod]
    public void EveryActualCollapseAndRestoreNotifiesAndPreservesBusinessContent()
    {
        var page=new ContentPage();var root=new Grid {RowDefinitions=[new(GridLength.Auto),new(GridLength.Star)]};
        var toolbar=new Grid();var body=new Grid();var operations=new Grid();
        var input=new Entry {Text="保留正在录入的单据"};operations.Add(input);body.Add(operations);
        root.Add(toolbar);root.Add(body,0,1);page.Content=root;
        Shell.SetNavBarIsVisible(page,true);Shell.SetTabBarIsVisible(page,true);
        var controller=new PosFocusController(page,root,toolbar,body,operations,()=>"本店");
        var states=new List<bool>();controller.StateChanged+=states.Add;
        controller.Collapse();controller.Collapse();
        Assert.IsTrue(controller.IsCollapsed);CollectionAssert.AreEqual(new[]{true},states);
        Assert.IsFalse(Shell.GetNavBarIsVisible(page));Assert.IsFalse(Shell.GetTabBarIsVisible(page));
        Assert.AreEqual("保留正在录入的单据",input.Text);Assert.AreSame(operations,input.Parent);
        Assert.IsTrue(controller.Restore());Assert.IsFalse(controller.Restore());
        CollectionAssert.AreEqual(new[]{true,false},states);
        Assert.AreSame(body,operations.Parent);Assert.AreSame(operations,input.Parent);
        Assert.IsTrue(Shell.GetNavBarIsVisible(page));Assert.IsTrue(Shell.GetTabBarIsVisible(page));
        controller.Collapse();controller.Restore();
        CollectionAssert.AreEqual(new[]{true,false,true,false},states);
    }
}
