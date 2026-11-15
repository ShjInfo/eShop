using eShop.ClientApp.Models.Shops;

namespace ClientApp.UnitTests.ViewModels;

[TestClass]
public class ShopCategorySelectionViewModelTests
{
    private static ApplicationCategoryOption[] Categories(int count) => Enumerable.Range(1,count).Select(id => new ApplicationCategoryOption(id,$"分类 {id:D4}")).ToArray();

    [TestMethod]
    public void LargeCategoryListHasBoundedPagesAndEveryCategoryCanBeReached()
    {
        var vm = new ShopCategorySelectionViewModel(Categories(533));
        var ids = new List<int>();
        Assert.IsFalse(vm.CanGoPrevious);
        do
        {
            Assert.IsTrue(vm.VisibleCategories.Count <= 25);
            ids.AddRange(vm.VisibleCategories.Select(x=>x.Id));
            if (!vm.CanGoNext) break;
            vm.NextCommand.Execute(null);
        } while (true);
        CollectionAssert.AreEqual(Enumerable.Range(1,533).ToArray(),ids.ToArray());
        Assert.HasCount(8,vm.VisibleCategories);
        Assert.IsFalse(vm.NextCommand.CanExecute(null));
        vm.PreviousCommand.Execute(null);
        Assert.AreEqual(501,vm.VisibleCategories[0].Id);
    }

    [TestMethod]
    public void SearchResetsPageAndClearingSearchRestoresCategories()
    {
        var vm = new ShopCategorySelectionViewModel(Categories(533));
        vm.NextCommand.Execute(null);
        vm.SearchText = "分类 0533";
        Assert.HasCount(1,vm.VisibleCategories);
        Assert.AreEqual(533,vm.VisibleCategories[0].Id);
        Assert.IsFalse(vm.CanGoPrevious); Assert.IsFalse(vm.CanGoNext);
        vm.SearchText = "没有这个分类";
        Assert.IsEmpty(vm.VisibleCategories);
        vm.SearchText = "  ";
        Assert.HasCount(25,vm.VisibleCategories);
        Assert.AreEqual(1,vm.VisibleCategories[0].Id);
    }

    [TestMethod]
    public void SearchSupportsChineseAndCaseInsensitiveEnglishAndEmptyList()
    {
        var vm = new ShopCategorySelectionViewModel([new(1,"餐饮"),new(2,"Retail")]);
        vm.SearchText = "餐"; Assert.AreEqual(1,vm.VisibleCategories.Single().Id);
        vm.SearchText = "retail"; Assert.AreEqual(2,vm.VisibleCategories.Single().Id);
        var empty = new ShopCategorySelectionViewModel([]);
        Assert.IsEmpty(empty.VisibleCategories); Assert.IsFalse(empty.CanGoNext); Assert.IsFalse(empty.CanGoPrevious);
    }
}
