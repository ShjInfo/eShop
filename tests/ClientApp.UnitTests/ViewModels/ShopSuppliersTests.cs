using CommunityToolkit.Mvvm.ComponentModel;
using eShop.ClientApp.Services.Shops;
using eShop.ClientApp.Views;
using eShop.Suppliers;
using Microsoft.Maui;
using Microsoft.Maui.Controls;
using Microsoft.Maui.Dispatching;

namespace ClientApp.UnitTests.ViewModels;

[TestClass,DoNotParallelize]
public sealed class ShopSuppliersTests
{
    [TestMethod]
    public async Task DeleteButtonConfirmsAndKeepsSupplierOnCancellationOrFailure()
    {
        var old=DispatcherProvider.Current;DispatcherProvider.SetCurrent(new DispatcherFactory());
        try
        {
            var service=new Suppliers();var dialogs=new Dialogs{Confirm=false};var vm=new ShopSuppliersViewModel(service,service,new Navigation(),dialogs);vm.ApplyQueryAttributes(new Dictionary<string,object>{{"shopId",12}});
            var page=new ShopSuppliersView(vm);await vm.InitializeAsync();var item=vm.Items.Single();var row=(View)page.FindByName<CollectionView>("SupplierList").ItemTemplate.CreateContent();row.BindingContext=item;
            var delete=Walk(row).OfType<Button>().Single(x=>x.Text=="删除");((IButtonController)delete).SendClicked();Assert.AreEqual(0,service.Deletes);Assert.HasCount(1,vm.Items);StringAssert.Contains(dialogs.Message,"商品本身会保留");
            dialogs.Confirm=true;service.Fail=true;((IButtonController)delete).SendClicked();Assert.HasCount(1,vm.Items);StringAssert.Contains(vm.Message,"删除失败");Assert.IsFalse(vm.IsWorking);
            service.Fail=false;((IButtonController)delete).SendClicked();Assert.IsEmpty(vm.Items);Assert.AreEqual(12,service.LastShop);Assert.AreEqual(1L,service.DeletedId);Assert.AreEqual(1L,service.DeletedRevision);StringAssert.Contains(vm.Message,"商品已保留");
        }
        finally{DispatcherProvider.SetCurrent(old);}
    }
    [TestMethod]
    public async Task DeleteLastPageReturnsToPreviousPageAndUnsavedDraftDoesNotCallApi()
    {
        var service=new Suppliers{SupplierCount=21};var vm=new ShopSuppliersViewModel(service,service,new Navigation(),new Dialogs());vm.ApplyQueryAttributes(new Dictionary<string,object>{{"shopId",12}});await vm.InitializeAsync();await vm.NextCommand.ExecuteAsync(null);
        Assert.HasCount(1,vm.Items);await vm.DeleteAsync(vm.Items.Single());Assert.HasCount(20,vm.Items);Assert.AreEqual(0,service.LastSupplierPage);Assert.IsFalse(vm.CanPrevious);
        await vm.AddCommand.ExecuteAsync(null);var draft=vm.Items.Single(x=>x.Id==0);var calls=service.Deletes;await vm.DeleteAsync(draft);Assert.AreEqual(calls,service.Deletes);Assert.IsFalse(vm.Items.Any(x=>x.Id==0));
        service.FailRefreshAfterDelete=true;await vm.DeleteAsync(vm.Items.First());Assert.HasCount(19,vm.Items);StringAssert.Contains(vm.Message,"已删除，列表刷新失败");
    }
    private sealed class Dialogs:IDialogService
    {
        public bool Confirm=true;public string Message="";
        public Task ShowAlertAsync(string message,string title,string buttonLabel)=>Task.CompletedTask;
        public Task<bool> ShowConfirmationAsync(string message,string title,string accept,string cancel){Message=message;Assert.AreEqual("删除",accept);return Task.FromResult(Confirm);}
    }
    [TestMethod]
    public async Task DetailButtonsProductSelectionAndLinksUseCurrentShopAndExactProduct()
    {
        var old=DispatcherProvider.Current;DispatcherProvider.SetCurrent(new DispatcherFactory());
        try
        {
            var service=new Suppliers();var navigation=new Navigation();var vm=new ShopSuppliersViewModel(service,service,navigation);vm.ApplyQueryAttributes(new Dictionary<string,object>{{"shopId",12}});
            var page=new ShopSuppliersView(vm);await vm.InitializeAsync();var item=vm.Items.Single();
            var row=(View)page.FindByName<CollectionView>("SupplierList").ItemTemplate.CreateContent();row.BindingContext=item;
            ((IButtonController)Walk(row).OfType<Button>().Single(x=>x.Text=="详情")).SendClicked();Assert.IsTrue(item.IsExpanded);Assert.HasCount(20,item.ProductOptions);
            var checkbox=Walk(row).OfType<CheckBox>().Single(x=>x.BindingContext is SupplierProductChoice p&&p.Product.Id==2);checkbox.IsChecked=true;
            ((IButtonController)Walk(row).OfType<Button>().Single(x=>x.Text=="下一页商品")).SendClicked();Assert.HasCount(5,item.ProductOptions);item.ProductOptions.Single(x=>x.Product.Id==25).IsSelected=false;
            item.CustomerReviews="更新评价";item.Qualifications[0].Notes="更新营业执照说明";
            ((IButtonController)Walk(row).OfType<Button>().Single(x=>x.Text=="保存供货商资料")).SendClicked();
            CollectionAssert.AreEquivalent(new[]{1,2},service.LastSave!.ProductIds);Assert.AreEqual("更新评价",service.LastSave.CustomerReviews);Assert.AreEqual("更新营业执照说明",service.LastSave.BusinessLicense);
            ((IButtonController)Walk(row).OfType<Button>().Single(x=>x.Text=="商品1")).SendClicked();Assert.AreEqual("ShopWorkspace",navigation.Route);Assert.AreEqual(12,navigation.Query!["shopId"]);Assert.AreEqual(1,navigation.Query["productId"]);
            item.Qualifications[0].Notes="返回后保留的草稿";vm.Stop();await vm.InitializeAsync();Assert.AreSame(item,vm.Items.Single());Assert.AreEqual("返回后保留的草稿",item.Qualifications[0].Notes);
            var target=new ShopWorkspaceViewModel(service,null!,navigation);target.ApplyQueryAttributes(navigation.Query);await target.InitializeAsync();Assert.HasCount(1,target.Products);Assert.AreEqual(1,target.Products.Single().Id);Assert.IsTrue(target.HasLinkedProduct);
            await target.ClearLinkedProductCommand.ExecuteAsync(null);Assert.HasCount(20,target.Products);Assert.IsFalse(target.HasLinkedProduct);
            var nav=new AdminNavigationViewModel();nav.ConfigureAccess(false,true);Assert.AreEqual("ShopSuppliers",nav.Select("shop-suppliers")!.Route);nav.ConfigureAccess(true,false);Assert.IsNull(nav.Select("shop-suppliers"));
        }
        finally{DispatcherProvider.SetCurrent(old);}
    }
    [TestMethod]
    public async Task MaterialUploadKeepsDraftNotesAndUsesUpdatedRevision()
    {
        var service=new Suppliers();var vm=new ShopSuppliersViewModel(service,service,new Navigation());vm.ApplyQueryAttributes(new Dictionary<string,object>{{"shopId",12}});await vm.InitializeAsync();
        var row=vm.Items.Single();var qualification=row.Qualifications[0];qualification.Notes="未保存的说明";row.CustomerReviews="未保存的评价";
        await vm.UploadAsync(qualification,"营业执照.pdf",[1,2,3]);Assert.AreEqual(2L,row.Revision);Assert.IsTrue(qualification.HasDocument);Assert.AreEqual("未保存的说明",qualification.Notes);Assert.AreEqual("未保存的评价",row.CustomerReviews);
        CollectionAssert.AreEqual(new byte[]{1,2,3},(await vm.DownloadAsync(qualification)).Data);
        await vm.SaveAsync(row);Assert.AreEqual(2L,service.LastSave!.Revision);Assert.AreEqual("未保存的说明",service.LastSave.BusinessLicense);Assert.HasCount(1,row.Saved.Documents);
        service.Fail=true;qualification.Notes="失败时保留草稿";var version=row.Revision;await vm.UploadAsync(qualification,"替换.pdf",[4]);Assert.AreEqual(version,row.Revision);Assert.AreEqual("失败时保留草稿",qualification.Notes);StringAssert.Contains(vm.Message,"失败");
        await vm.SaveAsync(row);Assert.AreEqual("失败时保留草稿",qualification.Notes);Assert.AreEqual(version,row.Revision);
    }
    [TestMethod]
    public async Task NewSupplierRequiresContactAndSavesIntoOwnedShop()
    {
        var service=new Suppliers();var vm=new ShopSuppliersViewModel(service,service,new Navigation());vm.ApplyQueryAttributes(new Dictionary<string,object>{{"shopId",12}});await vm.InitializeAsync();await vm.AddCommand.ExecuteAsync(null);
        var row=vm.Items.Single(x=>x.Id==0);await vm.SaveAsync(row);Assert.IsNull(service.LastSave);StringAssert.Contains(vm.Message,"联系电话");
        await vm.UploadAsync(row.Qualifications[0],"执照.pdf",[1]);StringAssert.Contains(vm.Message,"先保存");
        row.Name="新供货商";row.Contact="联系人";row.Phone="13800000000";await vm.SaveAsync(row);Assert.IsTrue(row.Id>0);Assert.AreEqual(12,service.LastShop);
        var wrong=new ShopSuppliersViewModel(service,service,new Navigation());wrong.ApplyQueryAttributes(new Dictionary<string,object>{{"shopId",99}});await wrong.InitializeAsync();Assert.IsNull(wrong.CurrentShop);Assert.IsEmpty(wrong.Items);await wrong.SaveAsync(row);Assert.IsFalse(wrong.CanManage);
    }
    private static IEnumerable<IVisualTreeElement> Walk(IVisualTreeElement root)=>new[]{root}.Concat(root.GetVisualChildren().SelectMany(Walk));
    private sealed class Navigation:INavigationService
    {
        public string? Route;public IDictionary<string,object>? Query;
        public Task InitializeAsync()=>Task.CompletedTask;public void SetAuthenticationState(bool value){}
        public Task NavigateToAsync(string route,IDictionary<string,object>? routeParameters=null){Route=route;Query=routeParameters;return Task.CompletedTask;}
        public Task PopAsync()=>Task.CompletedTask;
    }
    private sealed class Suppliers:IShopSupplierService,IShopWorkspaceService
    {
        public ShopSupplier Stored=new(1,"供货商","联系人","13800000000","营业执照说明","税务登记说明","生产许可说明","检验说明","评价",1,DateTime.UtcNow,[new(1,"商品1"),new(25,"商品25")],[]);
        public SaveSupplier? LastSave;public bool Fail;public int LastShop;
        public int SupplierCount=1,Deletes,LastSupplierPage;public long DeletedId,DeletedRevision;public bool FailRefreshAfterDelete;
        private readonly Dictionary<string,byte[]> _documents=[];
        public Task<SupplierPage> GetSuppliersAsync(int shopId,string search,int page,CancellationToken ct)
        {if(FailRefreshAfterDelete&&Deletes>0)throw new InvalidOperationException("刷新失败");LastShop=shopId;LastSupplierPage=page;return Task.FromResult(new SupplierPage(page,20,SupplierCount,Enumerable.Range(1,SupplierCount).Select(x=>Stored with{Id=SupplierCount==1?Stored.Id:x}).Skip(page*20).Take(20).ToList()));}
        public Task DeleteSupplierAsync(int shopId,long id,long revision,CancellationToken ct)
        {if(Fail)throw new InvalidOperationException("删除失败");LastShop=shopId;DeletedId=id;DeletedRevision=revision;Deletes++;SupplierCount--;return Task.CompletedTask;}
        public Task<ShopSupplier> GetSupplierAsync(int shopId,long id,CancellationToken ct)=>Task.FromResult(Stored);
        public Task<ShopSupplier> SaveSupplierAsync(int shopId,long? id,SaveSupplier request,CancellationToken ct)
        {
            LastShop=shopId;if(Fail)throw new InvalidOperationException("保存失败");LastSave=request;
            Stored=new(id??2,request.Name,request.Contact,request.Phone,request.BusinessLicense,request.TaxRegistration,request.ProductionLicense,request.InspectionReport,request.CustomerReviews,request.Revision+1,DateTime.UtcNow,request.ProductIds.Select(x=>new SupplierProductRef(x,"商品"+x)).ToList(),id.HasValue?Stored.Documents:[]);return Task.FromResult(Stored);
        }
        public Task<SupplierDocumentUpdate> UploadSupplierDocumentAsync(int shopId,long id,string kind,long revision,string fileName,byte[] bytes,CancellationToken ct)
        {
            if(Fail)throw new InvalidOperationException("上传失败");var document=new SupplierDocumentInfo(kind,fileName,"application/pdf",bytes.Length,DateTime.UtcNow);_documents[kind]=bytes;
            Stored=Stored with{Revision=revision+1,Documents=[document]};return Task.FromResult(new SupplierDocumentUpdate(revision+1,document));
        }
        public Task<SupplierDocumentContent> GetSupplierDocumentAsync(int shopId,long id,string kind,CancellationToken ct)=>Task.FromResult(new SupplierDocumentContent(_documents[kind],"application/pdf"));
        public Task<List<ShopDirectoryEntry>> GetStoreDirectoryAsync(bool owned,CancellationToken ct)=>Task.FromResult(new List<ShopDirectoryEntry>{new(12,"本店","","",true)});
        public Task<ShopProductPage> GetStoreProductsAsync(int shopId,bool management,int page,string search,CancellationToken ct)=>GetStoreProductsAsync(shopId,management,page,search,ct,null,null!,null!,null!,null);
        public Task<ShopProductPage> GetStoreProductsAsync(int shopId,bool management,int page,string search,CancellationToken ct,bool? published,string category,string brand,string tag,int? productId)
        {var rows=Enumerable.Range(1,25).Where(x=>!productId.HasValue||x==productId).Select(x=>new ShopProduct{Id=x,Name="商品"+x}).Where(x=>x.Name.StartsWith(search??"")).ToList();return Task.FromResult(new ShopProductPage(page,20,rows.Count,rows.Skip(page*20).Take(20).ToList()));}
        public Task<ShopProduct> SaveStoreProductAsync(int shopId,ShopProduct product,CancellationToken ct)=>throw new NotSupportedException();
        public Task DeleteStoreProductAsync(int shopId,int productId,CancellationToken ct)=>throw new NotSupportedException();
    }
    private sealed class DispatcherFactory:IDispatcherProvider{public IDispatcher GetForCurrentThread()=>new Dispatcher();}
    private sealed class Dispatcher:IDispatcher
    {public bool IsDispatchRequired=>false;public bool Dispatch(Action action){action();return true;}public bool DispatchDelayed(TimeSpan delay,Action action){action();return true;}public IDispatcherTimer CreateTimer()=>throw new NotSupportedException();}
}
