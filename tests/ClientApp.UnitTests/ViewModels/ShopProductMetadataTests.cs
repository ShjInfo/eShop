using eShop.ClientApp.Services.Shops;
using eShop.ClientApp.Models.Catalog;
using eShop.ClientApp.Services.AppEnvironment;
using eShop.ClientApp.Services.Catalog;

namespace ClientApp.UnitTests.ViewModels;

[TestClass]
public sealed class ShopProductMetadataTests
{
    [TestMethod]
    public async Task PlatformSelectionTreeCollapsesWithoutChangingSelectionOrCopyScope()
    {
        var service=new MetadataService();service.ClearRows();var platform=new PlatformCatalog();
        platform.Types=[new(){Id=1,Type="根",DisplayOrder=0},new(){Id=2,Type="子",ParentId=1},new(){Id=3,Type="叶",ParentId=2},new(){Id=4,Type="其他根",DisplayOrder=1}];
        var vm=new ShopProductMetadataViewModel(service,null!,environment:new PlatformEnvironment(platform));vm.ApplyQueryAttributes(new Dictionary<string,object>{{"kind","categories"},{"shopId",12}});await vm.InitializeAsync();
        await vm.OpenPlatformCategoriesCommand.ExecuteAsync(null);Assert.HasCount(4,vm.PlatformCategoryRows);CollectionAssert.AreEqual(new[]{0,1,2,0},vm.PlatformCategoryRows.Select(x=>x.Depth).ToArray());
        var originalRows=vm.PlatformCategoryRows.ToArray();var stale=vm.PlatformCategoryRows.Single(x=>x.Category.Id==3);vm.SelectPlatformCategoryCommand.Execute(stale);CollectionAssert.AreEqual(originalRows,vm.PlatformCategoryRows.ToArray());Assert.AreEqual(3,vm.SelectedPlatformCategory.Id);Assert.AreEqual("叶",vm.CopiedCategoryName);
        Assert.HasCount(1,vm.PlatformCategoryRows.Where(x=>x.IsSelected).ToList());vm.CopiedCategoryName="自定义副本";
        vm.TogglePlatformCategoryCommand.Execute(vm.PlatformCategoryRows.Single(x=>x.Category.Id==1));Assert.HasCount(2,vm.PlatformCategoryRows);Assert.AreEqual(3,vm.SelectedPlatformCategory.Id);Assert.AreEqual("自定义副本",vm.CopiedCategoryName);
        vm.TogglePlatformCategoryCommand.Execute(vm.PlatformCategoryRows.Single(x=>x.Category.Id==1));Assert.HasCount(4,vm.PlatformCategoryRows);Assert.IsTrue(vm.PlatformCategoryRows.Single(x=>x.Category.Id==3).IsSelected);
        var child=vm.PlatformCategoryRows.Single(x=>x.Category.Id==2);vm.SelectPlatformCategoryCommand.Execute(child);vm.CopiedCategoryName="子树副本";
        vm.TogglePlatformCategoryCommand.Execute(vm.PlatformCategoryRows.Single(x=>x.Category.Id==2));Assert.HasCount(3,vm.PlatformCategoryRows);StringAssert.Contains(vm.PlatformCopySummary,"2 个分类");
        await vm.CopyPlatformCategoryCommand.ExecuteAsync(null);Assert.HasCount(2,service.LastTreeCopy!.Nodes);Assert.AreEqual(2,service.LastTreeCopy.RootSourceId);Assert.AreEqual("子树副本",service.LastTreeCopy.RootName);
        await vm.OpenPlatformCategoriesCommand.ExecuteAsync(null);Assert.IsNull(vm.SelectedPlatformCategory);Assert.HasCount(4,vm.PlatformCategoryRows);
        vm.SelectPlatformCategoryCommand.Execute(stale);Assert.IsNull(vm.SelectedPlatformCategory);
        vm.IsWorking=true;vm.SelectPlatformCategoryCommand.Execute(vm.PlatformCategoryRows[0]);Assert.IsNull(vm.SelectedPlatformCategory);vm.IsWorking=false;
    }

    [TestMethod]
    public async Task PlatformCategoryCopyIncludesAllDescendantsAndKeepsSourceIndependent()
    {
        var service=new MetadataService();service.ClearRows();var platform=new PlatformCatalog();
        platform.Types=[new(){Id=999,Type="商品",DisplayOrder=0},new(){Id=1001,ParentId=999,Type="服装",DisplayOrder=1},new(){Id=1002,ParentId=1001,Type="上衣",DisplayOrder=0},new(){Id=1003,ParentId=999,Type="鞋靴",DisplayOrder=2},new(){Id=1004,Type="其他",DisplayOrder=3}];
        var vm=new ShopProductMetadataViewModel(service,null!,new Confirmations{Accept=true},new PlatformEnvironment(platform));
        vm.ApplyQueryAttributes(new Dictionary<string,object>{{"kind","categories"},{"shopId",12}});await vm.InitializeAsync();
        vm.AddCommand.Execute(null);vm.EditName="本店父级";await vm.SaveCommand.ExecuteAsync(null);var parent=vm.Items.Single();
        await vm.OpenPlatformCategoriesCommand.ExecuteAsync(null);Assert.AreEqual("商品 / 服装 / 上衣",vm.PlatformCategories.Single(x=>x.Id==1002).DisplayPath);
        vm.SelectedPlatformCategory=vm.PlatformCategories.Single(x=>x.Id==999);StringAssert.Contains(vm.PlatformCopySummary,"4 个分类");
        vm.CopiedCategoryName="本店商品树";vm.CopyParentCategory=vm.ParentCategoryOptions.Single(x=>x.Id==parent.Id);
        await vm.CopyPlatformCategoryCommand.ExecuteAsync(null);Assert.AreEqual(4,service.LastTreeCopy!.Nodes.Length);Assert.IsFalse(service.LastTreeCopy.Nodes.Any(x=>x.SourceId==1004));
        Assert.HasCount(5,vm.Items);var root=vm.Items.Single(x=>x.Name=="本店商品树");var child=vm.Items.Single(x=>x.Name=="服装");var leaf=vm.Items.Single(x=>x.Name=="上衣");
        Assert.AreEqual(parent.Id,root.ParentId);Assert.AreEqual(root.Id,child.ParentId);Assert.AreEqual(child.Id,leaf.ParentId);Assert.AreEqual("本店父级 / 本店商品树 / 服装 / 上衣",leaf.DisplayPath);
        Assert.IsTrue(vm.Items.Where(x=>x.Id!=parent.Id).All(x=>!platform.Types.Any(source=>source.Id==x.Id)));
        vm.EditCommand.Execute(child);vm.EditName="本店服装";await vm.SaveCommand.ExecuteAsync(null);Assert.AreEqual("服装",platform.Types.Single(x=>x.Id==1001).Type);Assert.AreEqual(999,platform.Types.Single(x=>x.Id==1001).ParentId);
        await vm.DeleteCommand.ExecuteAsync(vm.Items.Single(x=>x.Id==leaf.Id));Assert.AreEqual(5,platform.Types.Count);Assert.IsTrue(platform.Types.Any(x=>x.Id==1002));
        await vm.OpenPlatformCategoriesCommand.ExecuteAsync(null);vm.SelectedPlatformCategory=vm.PlatformCategories.Single(x=>x.Id==1001);vm.CopiedCategoryName="独立子树";
        await vm.CopyPlatformCategoryCommand.ExecuteAsync(null);Assert.AreEqual(2,service.LastTreeCopy!.Nodes.Length);Assert.AreEqual(1001,service.LastTreeCopy.RootSourceId);Assert.IsNull(service.LastTreeCopy.Nodes.Single(x=>x.SourceId==1001).ParentSourceId);
    }

    [TestMethod]
    public async Task CategoryTreeSupportsChildrenCollapseMoveAndEditorPaths()
    {
        var service=new MetadataService();service.ClearRows();var dialogs=new Confirmations{Accept=true};
        var vm=new ShopProductMetadataViewModel(service,null!,dialogs,new PlatformEnvironment(new PlatformCatalog()));
        vm.ApplyQueryAttributes(new Dictionary<string,object>{{"kind","categories"},{"shopId",12}});await vm.InitializeAsync();
        vm.AddCommand.Execute(null);vm.EditName="服饰";await vm.SaveCommand.ExecuteAsync(null);var root=vm.Items.Single();
        vm.AddChildCommand.Execute(root);Assert.AreEqual(root.Id,vm.SelectedParentCategory.Id);vm.EditName="女装";await vm.SaveCommand.ExecuteAsync(null);var child=vm.Items.Single(x=>x.Name=="女装");
        Assert.AreEqual(root.Id,child.ParentId);vm.AddChildCommand.Execute(child);vm.EditName="连衣裙";await vm.SaveCommand.ExecuteAsync(null);var leaf=vm.Items.Single(x=>x.Name=="连衣裙");
        Assert.HasCount(3,vm.CategoryRows);CollectionAssert.AreEqual(new[]{0,1,2},vm.CategoryRows.Select(x=>x.Depth).ToArray());Assert.AreEqual("服饰 / 女装 / 连衣裙",leaf.Path);
        vm.ToggleCategoryCommand.Execute(vm.CategoryRows[0]);Assert.HasCount(1,vm.CategoryRows);Assert.HasCount(3,vm.Items);
        vm.ToggleCategoryCommand.Execute(vm.CategoryRows[0]);Assert.HasCount(3,vm.CategoryRows);
        vm.EditCommand.Execute(root);Assert.HasCount(1,vm.ParentCategoryOptions);vm.CancelEditCommand.Execute(null);
        vm.EditCommand.Execute(child);Assert.IsFalse(vm.ParentCategoryOptions.Any(x=>x.Id==leaf.Id||x.Id==child.Id));vm.EditName="女士服饰";await vm.SaveCommand.ExecuteAsync(null);
        leaf=vm.Items.Single(x=>x.Id==leaf.Id);Assert.AreEqual("服饰 / 女士服饰 / 连衣裙",leaf.Path);
        var editor=new ShopWorkspaceViewModel(service,dialogs,null!);editor.ApplyQueryAttributes(new Dictionary<string,object>{{"manage",true},{"shopId",12}});await editor.InitializeAsync();await editor.AddCommand.ExecuteAsync(null);
        var option=editor.CategoryChoices.Single(x=>x.Name==leaf.Name);Assert.AreEqual(leaf.Path,option.Path);editor.SelectedCategoryChoice=option;editor.ProductName="树形分类商品";await editor.SaveCommand.ExecuteAsync(null);Assert.AreEqual("连衣裙",service.SavedProduct!.CatalogTypeName);
        vm.SearchText="连衣裙";await vm.RefreshCommand.ExecuteAsync(null);Assert.HasCount(3,vm.CategoryRows);vm.SearchText="";await vm.RefreshCommand.ExecuteAsync(null);
        leaf=vm.Items.Single(x=>x.Id==leaf.Id);vm.EditCommand.Execute(leaf);vm.SelectedParentCategory=vm.ParentCategoryOptions[0];await vm.SaveCommand.ExecuteAsync(null);
        leaf=vm.Items.Single(x=>x.Id==leaf.Id);Assert.IsNull(leaf.ParentId);Assert.AreEqual("连衣裙",leaf.Path);
        await vm.OpenPlatformCategoriesCommand.ExecuteAsync(null);vm.SelectedPlatformCategory=vm.PlatformCategories[0];vm.CopyParentCategory=vm.ParentCategoryOptions.Single(x=>x.Id==child.Id);vm.CopiedCategoryName="平台复制子类";
        await vm.CopyPlatformCategoryCommand.ExecuteAsync(null);Assert.AreEqual(child.Id,vm.Items.Single(x=>x.Name=="平台复制子类").ParentId);Assert.AreEqual("",vm.SearchText);
        await vm.DeleteCommand.ExecuteAsync(leaf);Assert.IsFalse(vm.Items.Any(x=>x.Id==leaf.Id));Assert.IsTrue(vm.CanManage);
    }

    [TestMethod]
    public async Task RepeatedAddsAndPlatformCopiesShowAllCategoriesAndKeepAddAvailable()
    {
        var service=new MetadataService();service.ClearRows();var platform=new PlatformCatalog();
        var vm=new ShopProductMetadataViewModel(service,null!,new Confirmations(),new PlatformEnvironment(platform));
        vm.ApplyQueryAttributes(new Dictionary<string,object>{{"kind","categories"},{"shopId",12}});await vm.InitializeAsync();
        foreach(var name in new[]{"第一分类","第二分类"})
        {
            Assert.IsTrue(vm.CanManage);vm.AddCommand.Execute(null);Assert.IsTrue(vm.IsEditing);Assert.AreEqual("",vm.EditName);
            vm.EditName=name;await vm.SaveCommand.ExecuteAsync(null);Assert.IsFalse(vm.IsWorking);Assert.IsFalse(vm.IsEditing);
        }
        Assert.HasCount(2,vm.Items);await vm.OpenPlatformCategoriesCommand.ExecuteAsync(null);vm.SelectedPlatformCategory=vm.PlatformCategories[0];vm.CopiedCategoryName="复制分类甲";
        await vm.CopyPlatformCategoryCommand.ExecuteAsync(null);Assert.AreEqual("",vm.SearchText);Assert.HasCount(3,vm.Items);
        vm.AddCommand.Execute(null);vm.EditName="第四分类";await vm.SaveCommand.ExecuteAsync(null);Assert.HasCount(4,vm.Items);Assert.IsTrue(vm.CanManage);
        await vm.OpenPlatformCategoriesCommand.ExecuteAsync(null);vm.SelectedPlatformCategory=vm.PlatformCategories[1];vm.CopiedCategoryName="复制分类乙";
        await vm.CopyPlatformCategoryCommand.ExecuteAsync(null);Assert.HasCount(5,vm.Items);
        vm.SearchText="第一分类";await vm.RefreshCommand.ExecuteAsync(null);Assert.HasCount(1,vm.Items);
        vm.AddCommand.Execute(null);vm.EditName="第六分类";await vm.SaveCommand.ExecuteAsync(null);Assert.AreEqual("",vm.SearchText);Assert.HasCount(6,vm.Items);
        vm.AddCommand.Execute(null);vm.EditName="第七分类";service.FailSave=true;await vm.SaveCommand.ExecuteAsync(null);
        Assert.IsTrue(vm.IsEditing);Assert.IsTrue(vm.CanManage);Assert.AreEqual("第七分类",vm.EditName);
        service.FailSave=false;await vm.SaveCommand.ExecuteAsync(null);Assert.HasCount(7,vm.Items);Assert.HasCount(7,vm.Items.Select(x=>x.Id).Distinct().ToList());Assert.AreEqual(7,service.Saves);
    }

    [TestMethod]
    public async Task PlatformCategoryCopyIsIndependentAndAvailableInProductEditor()
    {
        var service=new MetadataService();var platform=new PlatformCatalog();var vm=new ShopProductMetadataViewModel(service,null!,new Confirmations(),new PlatformEnvironment(platform));
        vm.ApplyQueryAttributes(new Dictionary<string,object>{{"kind","categories"},{"shopId",12}});await vm.InitializeAsync();
        Assert.IsTrue(vm.IsCategoryPage);await vm.OpenPlatformCategoriesCommand.ExecuteAsync(null);Assert.IsTrue(vm.IsPlatformCategoryPickerVisible);Assert.HasCount(2,vm.PlatformCategories);
        await vm.CopyPlatformCategoryCommand.ExecuteAsync(null);Assert.AreEqual(0,service.Saves);StringAssert.Contains(vm.Message,"请先选择");
        vm.SelectedPlatformCategory=vm.PlatformCategories.Single(x=>x.Id==999);Assert.AreEqual("平台服饰",vm.CopiedCategoryName);Assert.AreNotSame(platform.Types[0],vm.SelectedPlatformCategory);
        vm.CopiedCategoryName=" 本店服饰 ";service.FailSave=true;await vm.CopyPlatformCategoryCommand.ExecuteAsync(null);Assert.IsTrue(vm.IsPlatformCategoryPickerVisible);Assert.AreEqual(" 本店服饰 ",vm.CopiedCategoryName);
        service.FailSave=false;await vm.CopyPlatformCategoryCommand.ExecuteAsync(null);Assert.IsFalse(vm.IsPlatformCategoryPickerVisible);Assert.AreEqual(12,service.LastShop);Assert.AreEqual("categories",service.LastKind);
        var copied=vm.Items.Single(x=>x.Name=="本店服饰");Assert.AreEqual("本店服饰",copied.Name);Assert.AreNotEqual(999L,copied.Id);Assert.AreEqual("平台服饰",platform.Types[0].Type);
        vm.EditCommand.Execute(copied);vm.EditName="店铺独立分类";await vm.SaveCommand.ExecuteAsync(null);Assert.AreEqual("平台服饰",platform.Types[0].Type);
        var editor=new ShopWorkspaceViewModel(service,new Confirmations(),null!);editor.ApplyQueryAttributes(new Dictionary<string,object>{{"manage",true},{"shopId",12}});await editor.InitializeAsync();await editor.AddCommand.ExecuteAsync(null);
        Assert.Contains("店铺独立分类",editor.CategoryOptions);editor.ProductName="关联分类商品";editor.ProductCategoryName="店铺独立分类";await editor.SaveCommand.ExecuteAsync(null);
        Assert.AreEqual("店铺独立分类",service.SavedProduct!.CatalogTypeName);Assert.AreEqual(12,service.LastShop);
        await editor.EditCommand.ExecuteAsync(service.SavedProduct);Assert.AreEqual("店铺独立分类",editor.ProductCategoryName);Assert.Contains(editor.ProductCategoryName,editor.CategoryOptions);
        platform.Types[0].Type="平台后续更名";Assert.AreEqual("店铺独立分类",service.SavedProduct.CatalogTypeName);
    }
    [TestMethod]
    public async Task PlatformCategoryCopyRespectsKindOwnershipAndLoadFailure()
    {
        var service=new MetadataService();var platform=new PlatformCatalog{Fail=true};var vm=new ShopProductMetadataViewModel(service,null!,environment:new PlatformEnvironment(platform));
        vm.ApplyQueryAttributes(new Dictionary<string,object>{{"kind","brands"}});await vm.InitializeAsync();Assert.IsFalse(vm.IsCategoryPage);
        await vm.OpenPlatformCategoriesCommand.ExecuteAsync(null);Assert.IsFalse(vm.IsPlatformCategoryPickerVisible);Assert.AreEqual(0,platform.Calls);
        vm.ApplyQueryAttributes(new Dictionary<string,object>{{"kind","categories"}});await vm.InitializeAsync();await vm.OpenPlatformCategoriesCommand.ExecuteAsync(null);
        Assert.IsTrue(vm.IsPlatformCategoryPickerVisible);Assert.IsEmpty(vm.PlatformCategories);StringAssert.Contains(vm.Message,"offline");Assert.AreEqual(0,service.Saves);
        platform.Fail=false;await vm.OpenPlatformCategoriesCommand.ExecuteAsync(null);Assert.HasCount(2,vm.PlatformCategories);vm.SelectedPlatformCategory=vm.PlatformCategories[0];vm.CopiedCategoryName=new string('a',401);
        await vm.CopyPlatformCategoryCommand.ExecuteAsync(null);Assert.AreEqual(0,service.Saves);vm.ClosePlatformCategoriesCommand.Execute(null);Assert.IsFalse(vm.IsPlatformCategoryPickerVisible);
        vm.ApplyQueryAttributes(new Dictionary<string,object>{{"kind","categories"},{"shopId",99}});await vm.InitializeAsync();var calls=platform.Calls;
        await vm.OpenPlatformCategoriesCommand.ExecuteAsync(null);Assert.AreEqual(calls,platform.Calls);Assert.IsFalse(vm.IsPlatformCategoryPickerVisible);Assert.AreEqual(0,service.Saves);
    }
    private sealed class PlatformCatalog:CatalogMockService,ICatalogService
    {
        public List<CatalogType> Types=[new(){Id=999,Type="平台服饰",DisplayOrder=2},new(){Id=1000,Type="平台家居",DisplayOrder=1}];
        public bool Fail;public int Calls;
        Task<IEnumerable<CatalogType>> ICatalogService.GetCatalogTypeAsync(){Calls++;if(Fail)throw new HttpRequestException("offline");return Task.FromResult<IEnumerable<CatalogType>>(Types);}
    }
    private sealed class PlatformEnvironment(ICatalogService catalog):IAppEnvironmentService
    {
        public ICatalogService CatalogService=>catalog;
        public eShop.ClientApp.Services.Basket.IBasketService BasketService=>null!;
        public eShop.ClientApp.Services.Order.IOrderService OrderService=>null!;
        public eShop.ClientApp.Services.Identity.IIdentityService IdentityService=>null!;
        public void UpdateDependencies(bool useMockServices){}
    }

    [TestMethod]
    [DataRow("categories")]
    [DataRow("brands")]
    [DataRow("tags")]
    public async Task MetadataCrudValidatesNameAndConfirmsDeletion(string kind)
    {
        var service=new MetadataService();var dialogs=new Confirmations();
        var vm=new ShopProductMetadataViewModel(service,null!,dialogs);
        vm.ApplyQueryAttributes(new Dictionary<string,object>{{"kind",kind}});await vm.InitializeAsync();
        vm.AddCommand.Execute(null);await vm.SaveCommand.ExecuteAsync(null);
        Assert.AreEqual(0,service.Saves);Assert.IsTrue(vm.IsEditing);
        vm.EditName=" 新增资料 ";await vm.SaveCommand.ExecuteAsync(null);
        Assert.AreEqual(1,service.Saves);Assert.IsFalse(vm.IsEditing);
        vm.SearchText="新增";await vm.RefreshCommand.ExecuteAsync(null);
        var added=vm.Items.Single();Assert.IsTrue(added.Id>0);Assert.AreEqual("新增资料",added.Name);
        vm.EditCommand.Execute(added);vm.EditName="新增资料改名";service.FailSave=true;
        await vm.SaveCommand.ExecuteAsync(null);Assert.IsTrue(vm.IsEditing);Assert.Contains("同名",vm.Message);
        service.FailSave=false;await vm.SaveCommand.ExecuteAsync(null);
        Assert.AreEqual(added.Id,vm.Items.Single().Id);Assert.AreEqual("新增资料改名",vm.Items.Single().Name);
        dialogs.Accept=false;await vm.DeleteCommand.ExecuteAsync(vm.Items.Single());Assert.AreEqual(0,service.Deletes);
        dialogs.Accept=true;await vm.DeleteCommand.ExecuteAsync(vm.Items.Single());Assert.AreEqual(1,service.Deletes);
        Assert.IsEmpty(vm.Items);Assert.Contains("商品本身会保留",dialogs.LastMessage);
        Assert.AreEqual(12,service.LastShop);Assert.AreEqual(kind,service.LastKind);
    }
    private sealed class Confirmations:IDialogService
    {
        public bool Accept;public string LastMessage="";
        public Task ShowAlertAsync(string message,string title,string buttonLabel)=>Task.CompletedTask;
        public Task<bool> ShowConfirmationAsync(string message,string title,string accept,string cancel){LastMessage=message;return Task.FromResult(Accept);}
    }
    [TestMethod]
    [DataRow("categories","商品分类","shop-product-categories")]
    [DataRow("brands","商品品牌","shop-product-brands")]
    [DataRow("tags","商品标签","shop-product-tags")]
    public async Task MetadataPageUsesOwnedShopAndSupportsSearchAndPaging(string kind,string title,string section)
    {
        var service=new MetadataService();var vm=new ShopProductMetadataViewModel(service,null!);
        vm.ApplyQueryAttributes(new Dictionary<string,object>{{"kind",kind}});
        await vm.InitializeAsync();
        Assert.IsTrue(service.Owned);Assert.AreEqual(12,service.LastShop);Assert.AreEqual(kind,service.LastKind);
        Assert.AreEqual(title,vm.Title);Assert.AreEqual(section,vm.Section);
        if(kind=="categories"){Assert.HasCount(51,vm.Items);Assert.IsFalse(vm.CanNext);Assert.IsFalse(vm.CanPrevious);}
        else
        {
            Assert.HasCount(50,vm.Items);Assert.IsTrue(vm.CanNext);Assert.IsFalse(vm.CanPrevious);
            await vm.NextCommand.ExecuteAsync(null);Assert.HasCount(1,vm.Items);Assert.IsTrue(vm.CanPrevious);Assert.IsFalse(vm.CanNext);
        }
        vm.SearchText="名称050";await vm.RefreshCommand.ExecuteAsync(null);
        Assert.AreEqual("名称050",vm.Items.Single().Name);Assert.AreEqual(0,service.LastPage);
        Assert.AreEqual(2,vm.Items.Single().ProductCount);
    }
    [TestMethod]
    public async Task UnmanagedRequestedShopDoesNotFallBackToAnotherShop()
    {
        var service=new MetadataService();var vm=new ShopProductMetadataViewModel(service,null!);
        vm.ApplyQueryAttributes(new Dictionary<string,object>{{"kind","tags"},{"shopId",99}});
        await vm.InitializeAsync();
        Assert.IsNull(vm.CurrentShop);Assert.IsEmpty(vm.Items);Assert.AreEqual(0,service.Calls);
        Assert.Contains("不可访问",vm.Message);
    }
    [TestMethod]
    public async Task MultipleShopsRequireSelectionAndRejectUnmanagedEntries()
    {
        var service=new MetadataService{Multiple=true};var vm=new ShopProductMetadataViewModel(service,null!);
        await vm.InitializeAsync();Assert.IsTrue(vm.HasMultipleShops);Assert.AreEqual(0,service.Calls);
        await vm.SelectShopAsync(new(99,"其他店铺","","",true));Assert.AreEqual(0,service.Calls);
        await vm.SelectShopAsync(vm.Shops.Single(x=>x.Id==25));Assert.AreEqual(25,service.LastShop);
    }
    private sealed class MetadataService:IShopWorkspaceService
    {
        public bool Owned,Multiple,FailSave;public int LastShop,LastPage,Calls,Saves,Deletes;public string LastKind="";
        private readonly List<ShopMetadataFacet> _rows=Enumerable.Range(0,51).Select(i=>new ShopMetadataFacet($"名称{i:000}",2,i+1)).ToList();
        public void ClearRows()=>_rows.Clear();
        private long _nextId=52;
        public Task<ShopMetadataFacet> SaveShopMetadataAsync(int shopId,string kind,long? id,string name,CancellationToken ct)=>SaveShopMetadataAsync(shopId,kind,id,name,null,ct);
        public Task<ShopMetadataFacet> SaveShopMetadataAsync(int shopId,string kind,long? id,string name,long? parentId,CancellationToken ct)
        {
            if(FailSave)throw new InvalidOperationException("已存在同名资料");
            LastShop=shopId;LastKind=kind;Saves++;
            var parent=parentId??(id.HasValue?_rows.FirstOrDefault(x=>x.Id==id)?.ParentId:null);
            var row=new ShopMetadataFacet(name,0,id??_nextId++,parent is >0?parent:null);
            if(id.HasValue)_rows.RemoveAll(x=>x.Id==id.Value);_rows.Add(row);return Task.FromResult(row);
        }
        public ShopCategoryCopyRequest? LastTreeCopy;
        public async Task<ShopCategoryCopyResult> CopyShopCategoryTreeAsync(int shopId,ShopCategoryCopyRequest request,CancellationToken ct)
        {
            LastTreeCopy=request;var ids=new Dictionary<int,long>();
            foreach(var node in request.Nodes)
            {
                var parent=node.SourceId==request.RootSourceId?request.ParentId:ids[node.ParentSourceId!.Value];
                var row=await SaveShopMetadataAsync(shopId,"categories",null,node.SourceId==request.RootSourceId?request.RootName:node.Name,parent,ct);ids.Add(node.SourceId,row.Id);
            }
            return new(ids[request.RootSourceId],ids.Count);
        }
        public Task DeleteShopMetadataAsync(int shopId,string kind,long id,CancellationToken ct)
        {LastShop=shopId;LastKind=kind;Deletes++;_rows.RemoveAll(x=>x.Id==id);return Task.CompletedTask;}
        public Task<List<ShopDirectoryEntry>> GetStoreDirectoryAsync(bool owned,CancellationToken ct)
        {
            Owned=owned;
            var rows=new List<ShopDirectoryEntry>{new(12,"本店","","",true),new(99,"非本店","","",false)};
            if(Multiple)rows.Add(new(25,"另一店铺","","",true));return Task.FromResult(rows);
        }
        public Task<ShopMetadataFacetPage> GetShopMetadataAsync(int shopId,string kind,string search,int pageIndex,int pageSize,CancellationToken ct)
        {
            LastShop=shopId;LastKind=kind;LastPage=pageIndex;Calls++;
            string Path(ShopMetadataFacet row,int depth=0)=>depth<50&&row.ParentId.HasValue&&_rows.FirstOrDefault(x=>x.Id==row.ParentId) is {} parent?Path(parent,depth+1)+" / "+row.Name:row.Name;
            var rows=_rows.Where(x=>x.Name.Contains(search)).Select(x=>x with{Path=Path(x),Depth=Path(x).Split(" / ").Length-1}).ToList();
            return Task.FromResult(new ShopMetadataFacetPage(pageIndex,pageSize,rows.Count,rows.Skip(pageIndex*pageSize).Take(pageSize).ToList()));
        }
        public Task<ShopProductPage> GetStoreProductsAsync(int shopId,bool management,int page,string search,CancellationToken ct)=>Task.FromResult(new ShopProductPage(page,20,0,[]));
        public ShopProduct? SavedProduct;
        public Task<ShopProduct> SaveStoreProductAsync(int shopId,ShopProduct product,CancellationToken ct){LastShop=shopId;product.Id=product.Id==0?3:product.Id;SavedProduct=product;return Task.FromResult(product);}
        public Task DeleteStoreProductAsync(int shopId,int productId,CancellationToken ct)=>throw new NotSupportedException();
    }
}
