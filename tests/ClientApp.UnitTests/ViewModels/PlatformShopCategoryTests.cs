using eShop.ClientApp.Services.Shops;

namespace ClientApp.UnitTests.ViewModels;

[TestClass]
public sealed class PlatformShopCategoryTests
{
    [TestMethod]
    public async Task ConnectionsContinuePastNestedBranchesAndStopAtLastVisibleSibling()
    {
        var vm=new PlatformShopCategoryViewModel(new CategoriesService{Hierarchy=true},null!);
        await vm.InitializeAsync();vm.ExpandAllCommand.Execute(null);
        var branch=vm.VisibleNodes.Single(x=>x.Category.Id==2);
        var leaf=vm.VisibleNodes.Single(x=>x.Category.Id==3);
        var last=vm.VisibleNodes.Single(x=>x.Category.Id==4);
        Assert.IsTrue(branch.HasFollowingSibling);Assert.IsFalse(leaf.HasFollowingSibling);Assert.IsFalse(last.HasFollowingSibling);
        CollectionAssert.AreEqual(new[]{0},leaf.ContinuingAncestorLevels.ToArray());
        Assert.IsEmpty(last.ContinuingAncestorLevels);
        vm.SearchText="叶子";
        Assert.IsFalse(vm.VisibleNodes.Single(x=>x.Category.Id==2).HasFollowingSibling);
        Assert.IsEmpty(vm.VisibleNodes.Last().ContinuingAncestorLevels);
        vm.SearchText="";vm.VisibleNodes.Single(x=>x.Category.Id==2).ToggleCommand.Execute(null);
        CollectionAssert.AreEqual(new[]{1,2,4},vm.VisibleNodes.Select(x=>x.Category.Id).ToArray());
        Assert.IsTrue(vm.VisibleNodes[1].HasFollowingSibling);Assert.IsFalse(vm.VisibleNodes[2].HasFollowingSibling);
        vm.SearchText="分类 0001";Assert.HasCount(1,vm.VisibleNodes);Assert.IsFalse(vm.VisibleNodes.Single().HasVisibleChildren);
    }
    [TestMethod]
    public async Task TreeExpandsAndSearchRevealsAncestorsWithoutLosingExpansion()
    {
        var service = new CategoriesService { Hierarchy = true };
        var vm = new PlatformShopCategoryViewModel(service, null!);
        await vm.InitializeAsync();
        Assert.HasCount(1, vm.VisibleNodes);
        Assert.AreEqual(0, vm.VisibleNodes[0].Depth);
        vm.VisibleNodes[0].ToggleCommand.Execute(null);
        CollectionAssert.AreEqual(new[] {1,2,4}, vm.VisibleNodes.Select(x => x.Category.Id).ToArray());
        Assert.AreEqual(1, vm.VisibleNodes[1].Depth);
        vm.SearchText = "叶子";
        CollectionAssert.AreEqual(new[] {1,2,3}, vm.VisibleNodes.Select(x => x.Category.Id).ToArray());
        Assert.AreEqual(2, vm.VisibleNodes[2].Depth);
        Assert.IsFalse(vm.VisibleNodes[0].ToggleCommand.CanExecute(null));
        vm.SearchText = "不存在"; Assert.IsEmpty(vm.VisibleNodes);
        vm.SearchText = "";
        CollectionAssert.AreEqual(new[] {1,2,4}, vm.VisibleNodes.Select(x => x.Category.Id).ToArray());
        vm.ExpandAllCommand.Execute(null); Assert.HasCount(4, vm.VisibleNodes);
        vm.CollapseAllCommand.Execute(null); Assert.HasCount(1, vm.VisibleNodes);
        vm.SearchText = "3";
        Assert.AreEqual(3, vm.VisibleNodes.Last().Category.Id);
        vm.VisibleNodes.Last().EditCommand.Execute(null);
        Assert.AreEqual(3, vm.SelectedCategory.Id);
    }

    [TestMethod]
    public async Task EditingValidatesInputAndKeepsChangesOnFailure()
    {
        var service = new CategoriesService();
        var vm = new PlatformShopCategoryViewModel(service, null!);
        await vm.InitializeAsync();
        vm.VisibleNodes.First().EditCommand.Execute(null);
        vm.CategoryName = " ";
        await vm.SaveCommand.ExecuteAsync(null);
        Assert.AreEqual(0, service.Saves);
        vm.CategoryName = "新的分类"; vm.DisplayOrder = "-1";
        await vm.SaveCommand.ExecuteAsync(null);
        Assert.AreEqual(0, service.Saves);
        vm.DisplayOrder = "7"; service.Fail = true;
        await vm.SaveCommand.ExecuteAsync(null);
        Assert.AreEqual("新的分类", vm.CategoryName);
        Assert.IsFalse(vm.IsWorking);
        Assert.IsFalse(string.IsNullOrWhiteSpace(vm.Message));
        service.Fail = false; vm.Published = false;
        await vm.SaveCommand.ExecuteAsync(null);
        Assert.AreEqual("新的分类", vm.SelectedCategory.Name);
        Assert.AreEqual(7, vm.SelectedCategory.DisplayOrder);
        Assert.IsFalse(vm.SelectedCategory.Published);
        Assert.AreEqual("店铺分类已保存。", vm.Message);
        vm.CancelEditCommand.Execute(null);
        Assert.IsFalse(vm.HasSelection);
    }

    [TestMethod]
    public async Task OrphansSelfReferencesAndCyclesRemainReachableExactlyOnce()
    {
        var service = new CategoriesService { BrokenHierarchy = true };
        var vm = new PlatformShopCategoryViewModel(service, null!);
        await vm.InitializeAsync();
        vm.ExpandAllCommand.Execute(null);
        CollectionAssert.AreEquivalent(new[] {1,2,3,4}, vm.VisibleNodes.Select(x => x.Category.Id).ToArray());
        vm.SearchText = "分类";
        Assert.HasCount(4, vm.VisibleNodes);
    }

    [TestMethod]
    public async Task LargeTreeSupportsAllCategoriesAndRetainsBranchAfterEditing()
    {
        var service = new CategoriesService();
        var vm = new PlatformShopCategoryViewModel(service, null!);
        await vm.InitializeAsync();
        Assert.HasCount(545, vm.VisibleNodes);
        service.Hierarchy = true;
        await vm.RefreshCommand.ExecuteAsync(null);
        vm.ExpandAllCommand.Execute(null);
        vm.VisibleNodes.Single(x => x.Category.Id == 3).EditCommand.Execute(null);
        vm.CategoryName = "修改叶子";
        await vm.SaveCommand.ExecuteAsync(null);
        vm.CancelEditCommand.Execute(null);
        Assert.HasCount(4, vm.VisibleNodes);
        Assert.AreEqual(2, vm.VisibleNodes.Single(x => x.Category.Id == 3).Depth);
    }

    private sealed class CategoriesService : IShopCategoryManagementService
    {
        public bool Fail;
        public bool Hierarchy;
        public bool BrokenHierarchy;
        public int Saves;
        public Task<List<ManagedShopCategory>> GetShopCategoriesAsync(CancellationToken ct) =>
            Task.FromResult(BrokenHierarchy
                ? new List<ManagedShopCategory> { Row(1,999),Row(2,2),Row(3,4),Row(4,3) }
                : Hierarchy ? new List<ManagedShopCategory> { Row(1,null),Row(2,1),Row(3,2) with {Name="叶子"},Row(4,1) }
                : Enumerable.Range(1,545).Select(id => Row(id,null)).ToList());
        private static ManagedShopCategory Row(int id,int? parent) => new(id,$"分类 {id:D4}","",parent,true,false,0,DateTime.UtcNow);
        public Task<ManagedShopCategory> UpdateShopCategoryAsync(int id, UpdateShopCategory request, CancellationToken ct)
        {
            Saves++;
            if (Fail) throw new HttpRequestException("offline");
            return Task.FromResult(new ManagedShopCategory(id,request.Name,request.Description,Hierarchy && id == 3 ? 2 : null,request.Published,false,request.DisplayOrder,DateTime.UtcNow));
        }
    }
}
