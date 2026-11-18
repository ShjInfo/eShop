using eShop.ClientApp.Models.Catalog;
using eShop.ClientApp.Services.Shops;
using eShop.ClientApp.Views;
using Microsoft.Maui;
using Microsoft.Maui.Controls;
using Microsoft.Maui.Dispatching;

namespace ClientApp.UnitTests.Views;

[TestClass, DoNotParallelize]
public sealed class ShopTemplateCopyClickTests
{
    [TestMethod]
    public async Task EditorCategoryTreeButtonsAndNameTapSelectAndSaveShopCategory()
    {
        var originalDispatcher=DispatcherProvider.Current;DispatcherProvider.SetCurrent(new TestDispatcherProvider());
        try
        {
            var service=new ChoiceService{HierarchicalCategories=true};var vm=new ShopWorkspaceViewModel(service,null!,null!);vm.ApplyQueryAttributes(new Dictionary<string,object>{{"manage",true}});vm.CurrentShop=new ShopDirectoryEntry(12,"本店","","",true);
            var page=new ShopWorkspaceView(vm);await vm.AddCommand.ExecuteAsync(null);var tree=page.FindByName<CollectionView>("EditorCategoryTree");Assert.AreSame(vm.EditorCategoryRows,tree.ItemsSource);Assert.HasCount(3,vm.EditorCategoryRows);
            var visibility=page.FindByName<Switch>("CategoryTreeVisibilitySwitch");Assert.IsFalse(visibility.IsToggled);Assert.IsFalse(tree.IsVisible);visibility.IsToggled=true;
            View Row(long id){var row=(View)tree.ItemTemplate.CreateContent();row.BindingContext=vm.EditorCategoryRows.Single(x=>x.Category.Id==id);return row;}
            var root=Row(901);((IButtonController)Walk(root).OfType<Button>().Single(x=>x.Text=="▾")).SendClicked();Assert.HasCount(1,vm.EditorCategoryRows);Assert.IsNull(vm.SelectedCategoryChoice);
            root=Row(901);((IButtonController)Walk(root).OfType<Button>().Single(x=>x.Text=="▸")).SendClicked();Assert.HasCount(3,vm.EditorCategoryRows);
            var child=Row(902);var choose=Walk(child).OfType<Button>().Single(x=>x.Text=="选择");((IButtonController)choose).SendClicked();Assert.AreEqual("子分类",vm.ProductCategoryName);Assert.AreEqual("已选择",choose.Text);
            var leaf=Row(903);var label=Walk(leaf).OfType<Label>().Single(x=>x.Text=="叶子分类");var tap=label.GestureRecognizers.OfType<TapGestureRecognizer>().Single();
            typeof(ShopWorkspaceView).GetMethod("OnEditorCategoryTapped",System.Reflection.BindingFlags.Instance|System.Reflection.BindingFlags.NonPublic)!.Invoke(page,[tap,null]);
            Assert.AreEqual("叶子分类",vm.ProductCategoryName);Assert.AreEqual("根分类 / 子分类 / 叶子分类",vm.SelectedCategoryChoice.Path);Assert.AreEqual("选择",choose.Text);
            Assert.IsTrue(visibility.IsToggled);Assert.IsTrue(tree.IsVisible);
            visibility.IsToggled=false;Assert.IsFalse(tree.IsVisible);Assert.AreEqual("叶子分类",vm.ProductCategoryName);Assert.AreEqual("根分类 / 子分类 / 叶子分类",vm.SelectedCategoryChoice.Path);
            visibility.IsToggled=true;Assert.IsTrue(tree.IsVisible);Assert.IsTrue(vm.EditorCategoryRows.Single(x=>x.Category.Id==903).IsSelected);
            vm.ProductName="表单树选择商品";await vm.SaveCommand.ExecuteAsync(null);Assert.AreEqual("叶子分类",service.Saved!.CatalogTypeName);
        }
        finally{DispatcherProvider.SetCurrent(originalDispatcher);}
    }

    [TestMethod]
    public void PlatformCategoryTreeButtonsAndNameTapChooseCorrectNode()
    {
        var originalDispatcher=DispatcherProvider.Current;DispatcherProvider.SetCurrent(new TestDispatcherProvider());
        try
        {
            var vm=new ShopProductMetadataViewModel(new ChoiceService(),null!);var page=new ShopProductMetadataView(vm);
            vm.CurrentShop=new ShopDirectoryEntry(12,"本店","","",true);vm.IsPlatformCategoryPickerVisible=true;
            var root=new CatalogType{Id=1,Type="根",Path="根"};var child=new CatalogType{Id=2,Type="子",ParentId=1,Path="根 / 子"};var leaf=new CatalogType{Id=3,Type="叶",ParentId=2,Path="根 / 子 / 叶"};
            vm.PlatformCategories.Add(root);vm.PlatformCategories.Add(child);vm.PlatformCategories.Add(leaf);vm.SelectedPlatformCategory=root;
            var tree=page.FindByName<CollectionView>("PlatformCategoryTree");Assert.AreSame(vm.PlatformCategoryRows,tree.ItemsSource);
            View Row(int id){var row=(View)tree.ItemTemplate.CreateContent();row.BindingContext=vm.PlatformCategoryRows.Single(x=>x.Category.Id==id);return row;}
            var rootRow=Row(1);var toggle=Walk(rootRow).OfType<Button>().Single(x=>x.Text=="▾");
            ((IButtonController)toggle).SendClicked();Assert.HasCount(1,vm.PlatformCategoryRows);Assert.AreSame(root,vm.SelectedPlatformCategory);
            rootRow=Row(1);toggle=Walk(rootRow).OfType<Button>().Single(x=>x.Text=="▸");((IButtonController)toggle).SendClicked();Assert.HasCount(3,vm.PlatformCategoryRows);
            var childRow=Row(2);var choose=Walk(childRow).OfType<Button>().Single(x=>x.Text=="选择");((IButtonController)choose).SendClicked();Assert.AreSame(child,vm.SelectedPlatformCategory);StringAssert.Contains(vm.PlatformCopySummary,"2 个分类");
            var leafRow=Row(3);var name=Walk(leafRow).OfType<Label>().Single(x=>x.Text=="叶");var tap=name.GestureRecognizers.OfType<TapGestureRecognizer>().Single();
            typeof(ShopProductMetadataView).GetMethod("OnPlatformCategoryTapped",System.Reflection.BindingFlags.Instance|System.Reflection.BindingFlags.NonPublic)!.Invoke(page,[tap,null]);
            Assert.AreSame(leaf,vm.SelectedPlatformCategory);Assert.AreEqual("叶",vm.CopiedCategoryName);Assert.HasCount(1,vm.PlatformCategoryRows.Where(x=>x.IsSelected).ToList());
        }
        finally{DispatcherProvider.SetCurrent(originalDispatcher);}
    }

    [TestMethod]
    public void PreviewDoubleTapTogglesZoomAndRecentersWithoutChangingImage()
    {
        var originalDispatcher=DispatcherProvider.Current;DispatcherProvider.SetCurrent(new TestDispatcherProvider());
        try
        {
            var vm=new ShopWorkspaceViewModel(new ChoiceService(),null!,null!);var page=new ShopWorkspaceView(vm);
            var image=page.FindByName<Grid>("ImagePreviewViewport").Children.OfType<Image>().Single();
            var tap=image.GestureRecognizers.OfType<TapGestureRecognizer>().Single();Assert.AreEqual(2,tap.NumberOfTapsRequired);Assert.IsNotNull(tap.Command);
            tap.Command.Execute(null);Assert.AreEqual(1d,vm.PreviewZoom);Assert.IsFalse(vm.IsImagePreviewVisible);
            vm.IsEditing=true;var source=ImageSource.FromStream(()=>new MemoryStream(new byte[]{137,80,78,71,13,10,26,10}));vm.OpenImagePreview(source,"双击预览");
            tap.Command.Execute(null);Assert.AreEqual(2d,vm.PreviewZoom);Assert.AreEqual(0d,vm.PreviewOffsetX);Assert.AreEqual(0d,vm.PreviewOffsetY);
            vm.PreviewOffsetX=80;vm.PreviewOffsetY=-50;tap.Command.Execute(null);
            Assert.AreEqual(1d,vm.PreviewZoom);Assert.AreEqual(0d,vm.PreviewOffsetX);Assert.AreEqual(0d,vm.PreviewOffsetY);
            vm.HandleImagePreviewWheel(120,600,150,800,600);Assert.AreEqual(1.5d,vm.PreviewZoom);tap.Command.Execute(null);Assert.AreEqual(1d,vm.PreviewZoom);
            Assert.AreSame(source,vm.PreviewPhoto);Assert.AreEqual("双击预览",vm.PreviewCaption);Assert.IsTrue(vm.IsEditing);Assert.IsTrue(vm.IsImagePreviewVisible);
            vm.CloseImagePreviewCommand.Execute(null);tap.Command.Execute(null);Assert.IsFalse(vm.IsImagePreviewVisible);Assert.IsNull(vm.PreviewPhoto);
        }
        finally{DispatcherProvider.SetCurrent(originalDispatcher);}
    }

    [TestMethod]
    public void ProductSummaryThumbnailOpensZoomPreviewWithoutExpandingOrEditing()
    {
        var originalDispatcher=DispatcherProvider.Current;DispatcherProvider.SetCurrent(new TestDispatcherProvider());
        try
        {
            var vm=new ShopWorkspaceViewModel(new ChoiceService(),null!,null!);
            vm.ApplyQueryAttributes(new Dictionary<string,object>{{"manage",true}});vm.CurrentShop=new ShopDirectoryEntry(12,"本店","","",true);
            var page=new ShopWorkspaceView(vm);var content=page.Content;
            var product=new ShopProduct{Id=1,Name="缩略图商品",Picture=[137,80,78,71,13,10,26,10],Price=12.5m};vm.Products.Add(product);
            var row=(View)page.FindByName<CollectionView>("ProductManagementList").ItemTemplate.CreateContent();row.BindingContext=product;
            var summary=Walk(row).OfType<Grid>().Single(x=>x.StyleId=="ProductSummary");var thumbnail=Walk(summary).OfType<Image>().Single();
            var tap=thumbnail.GestureRecognizers.OfType<TapGestureRecognizer>().Single();
            void Tap()=>typeof(ShopWorkspaceView).GetMethod("OnListProductImageTapped",System.Reflection.BindingFlags.Instance|System.Reflection.BindingFlags.NonPublic)!.Invoke(page,[tap,null]);
            Tap();Assert.IsTrue(vm.IsImagePreviewVisible);Assert.IsNotNull(vm.PreviewPhoto);StringAssert.Contains(vm.PreviewCaption,product.Name);
            Assert.IsFalse(vm.IsEditing);Assert.IsFalse(product.IsExpanded);Assert.AreEqual(1d,vm.PreviewZoom);
            var zoom=Walk(page).OfType<Button>().Single(x=>x.Text=="放大");((IButtonController)zoom).SendClicked();Assert.AreEqual(1.5d,vm.PreviewZoom);
            var close=Walk(page).OfType<Button>().Single(x=>x.Text=="关闭预览");((IButtonController)close).SendClicked();Assert.IsFalse(vm.IsImagePreviewVisible);Assert.IsNull(vm.PreviewPhoto);
            Tap();Assert.AreEqual(1d,vm.PreviewZoom);vm.CloseImagePreviewCommand.Execute(null);
            var empty=new ShopProduct{Id=2,Name="无图片商品"};vm.Products.Add(empty);row.BindingContext=empty;Tap();Assert.IsFalse(vm.IsImagePreviewVisible);
            row.BindingContext=product;vm.Products.Remove(product);Tap();Assert.IsFalse(vm.IsImagePreviewVisible);
            Assert.AreSame(content,page.Content);Assert.AreEqual(12.5m,product.Price);Assert.IsFalse(product.IsExpanded);
        }
        finally{DispatcherProvider.SetCurrent(originalDispatcher);}
    }

    [TestMethod]
    public void ProductAccordionDetailsButtonExpandsOneRowAndKeepsSummaryVisible()
    {
        var originalDispatcher=DispatcherProvider.Current;DispatcherProvider.SetCurrent(new TestDispatcherProvider());
        try
        {
            var vm=new ShopWorkspaceViewModel(new ChoiceService(),null!,null!);
            vm.ApplyQueryAttributes(new Dictionary<string,object>{{"manage",true}});
            vm.CurrentShop=new ShopDirectoryEntry(12,"本店","","",true);var page=new ShopWorkspaceView(vm);
            var first=new ShopProduct{Id=1,Name="商品甲",Price=12.5m,Tags=["新品"],SupplierName="供货商甲",Barcode="00123",AvailableStock=8};
            var second=new ShopProduct{Id=2,Name="商品乙",Price=20,Tags=["精选"]};vm.Products.Add(first);vm.Products.Add(second);
            var template=page.FindByName<CollectionView>("ProductManagementList").ItemTemplate;
            View Row(ShopProduct product){var row=(View)template.CreateContent();row.BindingContext=product;return row;}
            var firstRow=Row(first);var secondRow=Row(second);
            Grid Summary(View row)=>Walk(row).OfType<Grid>().Single(x=>x.StyleId=="ProductSummary");
            Grid Details(View row)=>Walk(row).OfType<Grid>().Single(x=>x.StyleId=="ProductDetails");
            Button Toggle(View row)=>Summary(row).Children.OfType<Button>().Single();
            Assert.HasCount(3,Summary(firstRow).Children.OfType<Label>().ToList());Assert.AreEqual(4,Grid.GetColumn(Toggle(firstRow)));
            Assert.IsFalse(Details(firstRow).IsVisible);Assert.IsFalse(Details(secondRow).IsVisible);Assert.AreEqual("详情",Toggle(firstRow).Text);
            ((IButtonController)Toggle(firstRow)).SendClicked();Assert.IsTrue(first.IsExpanded);Assert.IsTrue(Details(firstRow).IsVisible);Assert.AreEqual("收起",Toggle(firstRow).Text);
            StringAssert.Contains(string.Join(";",Walk(Details(firstRow)).OfType<Label>().Select(x=>x.Text)),"00123");
            ((IButtonController)Toggle(secondRow)).SendClicked();Assert.IsFalse(first.IsExpanded);Assert.IsTrue(second.IsExpanded);Assert.IsFalse(Details(firstRow).IsVisible);
            firstRow.BindingContext=second;Assert.IsTrue(Details(firstRow).IsVisible);
            ((IButtonController)Toggle(secondRow)).SendClicked();Assert.IsFalse(second.IsExpanded);Assert.IsFalse(Details(firstRow).IsVisible);
            Assert.AreEqual(8,first.AvailableStock);Assert.AreEqual("00123",first.Barcode);Assert.AreEqual(12.5m,first.Price);
            var json=System.Text.Json.JsonSerializer.Serialize(first);
            Assert.IsFalse(json.Contains("isExpanded",StringComparison.OrdinalIgnoreCase));Assert.IsFalse(json.Contains("detailsButtonText",StringComparison.OrdinalIgnoreCase));
        }
        finally{DispatcherProvider.SetCurrent(originalDispatcher);}
    }

    [TestMethod]
    public async Task ProductFilterOptionsLoadAllPagesAndRetryAfterFailure()
    {
        var service=new ChoiceService{FailFilterMetadata=true,ManyCategories=true};service.Rows.Add(new ShopProduct{Id=1,Name="商品"});
        var vm=new ShopWorkspaceViewModel(service,null!,null!);vm.ApplyQueryAttributes(new Dictionary<string,object>{{"manage",true}});vm.CurrentShop=new ShopDirectoryEntry(12,"本店","","",true);
        await vm.RefreshCommand.ExecuteAsync(null);Assert.HasCount(1,vm.Products);StringAssert.Contains(vm.Message,"筛选选项加载失败");
        service.FailFilterMetadata=false;await vm.RefreshCommand.ExecuteAsync(null);
        Assert.HasCount(102,vm.FilterCategoryOptions);Assert.IsTrue(vm.FilterCategoryOptions.Any(x=>x.Name=="分类100"));Assert.AreEqual("",vm.Message);
        Assert.IsNull(vm.FilterCategoryOptions[0].Name);Assert.AreEqual("全部分类",vm.FilterCategoryOptions[0].DisplayName);
    }
    [TestMethod]
    public async Task MetadataPickersCombineWithPublicationSearchAndPaging()
    {
        var originalDispatcher=DispatcherProvider.Current;DispatcherProvider.SetCurrent(new TestDispatcherProvider());
        try
        {
            var service=new ChoiceService();service.Rows.AddRange(Enumerable.Range(1,45).Select(id=>new ShopProduct{
                Id=id,Name="组合商品",Published=id<=40,CatalogTypeName=id<=43?"分类二":"分类一",CatalogBrandName=id<=42?"品牌一":"品牌二",Tags=[id<=41?"标签二":"标签一"]}));
            service.Rows.Add(new ShopProduct{Id=46,Name="其它商品",CatalogTypeName="分类二",CatalogBrandName="品牌一",Tags=["标签二"]});
            var vm=new ShopWorkspaceViewModel(service,null!,null!);vm.ApplyQueryAttributes(new Dictionary<string,object>{{"manage",true}});
            vm.CurrentShop=new ShopDirectoryEntry(12,"本店","","",true);vm.SearchText="组合";var page=new ShopWorkspaceView(vm);
            await vm.RefreshCommand.ExecuteAsync(null);
            var category=page.FindByName<Picker>("CategoryFilterPicker");var brand=page.FindByName<Picker>("BrandFilterPicker");var tag=page.FindByName<Picker>("TagFilterPicker");
            void Choose(Picker picker,string? name)=>picker.SelectedItem=((IEnumerable<ProductFilterChoice>)picker.ItemsSource).Single(x=>x.Name==name);
            Choose(category,"分类二");StringAssert.Contains(vm.ManagementPageText,"43 条");
            Choose(brand,"品牌一");StringAssert.Contains(vm.ManagementPageText,"42 条");
            Choose(tag,"标签二");StringAssert.Contains(vm.ManagementPageText,"41 条");
            page.FindByName<Picker>("PublicationFilterPicker").SelectedIndex=1;StringAssert.Contains(vm.ManagementPageText,"40 条");
            await vm.NextCommand.ExecuteAsync(null);Assert.HasCount(20,vm.Products);Assert.AreEqual(1,service.LastPage);
            await vm.RefreshCommand.ExecuteAsync(null);Assert.AreEqual("分类二",((ProductFilterChoice)category.SelectedItem).Name);Assert.AreEqual("品牌一",((ProductFilterChoice)brand.SelectedItem).Name);
            page.FindByName<Picker>("PublicationFilterPicker").SelectedIndex=2;Assert.HasCount(1,vm.Products);Assert.AreEqual(41,vm.Products.Single().Id);Assert.AreEqual(0,service.LastPage);
            await vm.TogglePublicationCommand.ExecuteAsync(vm.Products[0]);Assert.IsEmpty(vm.Products);
            Choose(tag,null);Assert.HasCount(1,vm.Products);Choose(brand,null);Assert.HasCount(2,vm.Products);Choose(category,null);Assert.HasCount(4,vm.Products);
            Assert.AreEqual("组合",vm.SearchText);Assert.AreEqual(2,vm.PublicationFilterIndex);
            vm.CurrentShop=new ShopDirectoryEntry(99,"另一店","","",true);
            Assert.IsNull(vm.CategoryFilter.Name);Assert.IsNull(vm.BrandFilter.Name);Assert.IsNull(vm.TagFilter.Name);
        }
        finally{DispatcherProvider.SetCurrent(originalDispatcher);}
    }
    [TestMethod]
    public async Task PublicationPickerCombinesSearchPagingAndStatusChanges()
    {
        var originalDispatcher=DispatcherProvider.Current;DispatcherProvider.SetCurrent(new TestDispatcherProvider());
        try
        {
            var service=new ChoiceService();
            service.Rows.AddRange(Enumerable.Range(1,47).Select(id=>new ShopProduct{Id=id,Name="筛选商品",Published=id<=25}));
            service.Rows.Add(new ShopProduct{Id=48,Name="其它商品"});
            var vm=new ShopWorkspaceViewModel(service,null!,null!);vm.ApplyQueryAttributes(new Dictionary<string,object>{{"manage",true}});
            vm.CurrentShop=new ShopDirectoryEntry(12,"本店","","",true);vm.SearchText="筛选";
            var page=new ShopWorkspaceView(vm);var picker=page.FindByName<Picker>("PublicationFilterPicker");
            CollectionAssert.AreEqual(new[]{"全部状态","已上架","已下架"},picker.Items.ToArray());
            await vm.RefreshCommand.ExecuteAsync(null);Assert.HasCount(20,vm.Products);StringAssert.Contains(vm.ManagementPageText,"47 条");
            picker.SelectedIndex=1;Assert.IsTrue(vm.Products.All(x=>x.Published));StringAssert.Contains(vm.ManagementPageText,"25 条");
            await vm.NextCommand.ExecuteAsync(null);Assert.HasCount(5,vm.Products);Assert.AreEqual(1,service.LastPage);
            picker.SelectedIndex=2;Assert.AreEqual(0,service.LastPage);Assert.HasCount(20,vm.Products);Assert.IsTrue(vm.Products.All(x=>!x.Published));
            await vm.NextCommand.ExecuteAsync(null);Assert.HasCount(2,vm.Products);
            await vm.TogglePublicationCommand.ExecuteAsync(vm.Products[0]);Assert.HasCount(1,vm.Products);
            await vm.TogglePublicationCommand.ExecuteAsync(vm.Products[0]);Assert.HasCount(20,vm.Products);Assert.AreEqual(0,service.LastPage);
            picker.SelectedIndex=0;StringAssert.Contains(vm.ManagementPageText,"47 条");Assert.IsNull(service.LastFilter);
            vm.IsWorking=true;Assert.IsFalse(picker.IsEnabled);await vm.SelectPublicationFilterAsync(2);Assert.AreEqual(0,vm.PublicationFilterIndex);vm.IsWorking=false;
        }
        finally{DispatcherProvider.SetCurrent(originalDispatcher);}
    }
    [TestMethod]
    public void ProductRowHasSeparateEditAndDirectPublicationButtons()
    {
        var originalDispatcher=DispatcherProvider.Current;DispatcherProvider.SetCurrent(new TestDispatcherProvider());
        try
        {
            var service=new ChoiceService();var vm=new ShopWorkspaceViewModel(service,null!,null!);
            vm.ApplyQueryAttributes(new Dictionary<string,object>{{"manage",true}});vm.CurrentShop=new ShopDirectoryEntry(12,"本店","","",true);
            var page=new ShopWorkspaceView(vm);var product=new ShopProduct{Id=77,Name="状态商品",Published=true,AvailableStock=8};
            service.Rows.Add(product);vm.Products.Add(product);
            View Row(){var row=(View)page.FindByName<CollectionView>("ProductManagementList").ItemTemplate.CreateContent();row.BindingContext=vm.Products.Single();return row;}
            var row=Row();CollectionAssert.AreEquivalent(new[]{"详情","编辑","下架","删除"},Walk(row).OfType<Button>().Select(x=>x.Text).ToArray());
            ((IButtonController)Walk(row).OfType<Button>().Single(x=>x.Text=="下架")).SendClicked();
            Assert.AreEqual(1,service.PublicationCalls);Assert.IsFalse(vm.Products.Single().Published);Assert.AreEqual("商品已下架。",vm.Message);Assert.IsFalse(vm.IsEditing);
            row=Row();var publish=Walk(row).OfType<Button>().Single(x=>x.Text=="上架");
            ((IButtonController)publish).SendClicked();Assert.AreEqual(2,service.PublicationCalls);Assert.IsTrue(vm.Products.Single().Published);
            Assert.AreEqual("商品已上架。",vm.Message);Assert.AreEqual(8,product.AvailableStock);Assert.IsNull(service.Saved);
            row=Row();var unpublish=Walk(row).OfType<Button>().Single(x=>x.Text=="下架");
            service.FailPublication=true;((IButtonController)unpublish).SendClicked();
            Assert.IsTrue(product.Published);StringAssert.Contains(vm.Message,"切换失败");Assert.IsFalse(vm.IsWorking);
            vm.IsWorking=true;((IButtonController)unpublish).SendClicked();Assert.AreEqual(3,service.PublicationCalls);vm.IsWorking=false;
            vm.CurrentShop=new ShopDirectoryEntry(12,"只读","","",false);((IButtonController)unpublish).SendClicked();Assert.AreEqual(3,service.PublicationCalls);
        }
        finally{DispatcherProvider.SetCurrent(originalDispatcher);}
    }
    [TestMethod]
    public void ProductListDeleteButtonConfirmsRefreshesAndReportsFailure()
    {
        var originalDispatcher=DispatcherProvider.Current;DispatcherProvider.SetCurrent(new TestDispatcherProvider());
        try
        {
            var service=new ChoiceService();var dialogs=new DeleteDialogs();
            var vm=new ShopWorkspaceViewModel(service,dialogs,null!);
            vm.ApplyQueryAttributes(new Dictionary<string,object>{{"manage",true}});
            vm.CurrentShop=new ShopDirectoryEntry(12,"本店","","",true);var page=new ShopWorkspaceView(vm);
            var product=new ShopProduct{Id=77,Name="待删除商品"};var remaining=new ShopProduct{Id=78,Name="保留商品"};
            service.Rows.AddRange([product,remaining]);vm.Products.Add(product);vm.Products.Add(remaining);
            var row=(View)page.FindByName<CollectionView>("ProductManagementList").ItemTemplate.CreateContent();row.BindingContext=product;
            var delete=Walk(row).OfType<Button>().Single(x=>x.Text=="删除");
            ((IButtonController)delete).SendClicked();
            Assert.AreEqual(1,dialogs.Calls);StringAssert.Contains(dialogs.Message,product.Name);
            Assert.AreEqual(0,service.DeleteCalls);Assert.AreEqual(2,vm.Products.Count);
            dialogs.Confirm=true;service.FailDelete=true;((IButtonController)delete).SendClicked();
            Assert.AreEqual(1,service.DeleteCalls);Assert.AreEqual(2,vm.Products.Count);StringAssert.Contains(vm.Message,"删除失败");
            service.FailDelete=false;((IButtonController)delete).SendClicked();
            Assert.AreEqual(2,service.DeleteCalls);Assert.AreEqual(12,service.DeletedShop);Assert.AreEqual(77,service.DeletedProduct);
            Assert.HasCount(1,vm.Products);Assert.AreSame(remaining,vm.Products[0]);Assert.IsFalse(vm.IsWorking);
            vm.IsWorking=true;((IButtonController)delete).SendClicked();Assert.AreEqual(3,dialogs.Calls);StringAssert.Contains(vm.Message,"请稍后");
            vm.IsWorking=false;vm.CurrentShop=new ShopDirectoryEntry(12,"只读店铺","","",false);
            ((IButtonController)delete).SendClicked();Assert.AreEqual(3,dialogs.Calls);Assert.AreEqual(2,service.DeleteCalls);
        }
        finally{DispatcherProvider.SetCurrent(originalDispatcher);}
    }
    private sealed class DeleteDialogs:IDialogService
    {
        public bool Confirm;public int Calls;public string Message="";
        public Task ShowAlertAsync(string message,string title,string buttonLabel)=>Task.CompletedTask;
        public Task<bool> ShowConfirmationAsync(string message,string title,string accept,string cancel)
        {Calls++;Message=message;return Task.FromResult(Confirm);}
    }
    [TestMethod]
    public async Task ProductListEditButtonOpensCorrectProductAndSavesPublicationState()
    {
        var originalDispatcher=DispatcherProvider.Current;DispatcherProvider.SetCurrent(new TestDispatcherProvider());
        try
        {
            var service=new ChoiceService();var vm=new ShopWorkspaceViewModel(service,null!,null!);
            vm.ApplyQueryAttributes(new Dictionary<string,object>{{"manage",true}});
            vm.CurrentShop=new ShopDirectoryEntry(12,"本店","","",true);var page=new ShopWorkspaceView(vm);
            var editor=page.FindByName<Border>("ProductEditor");
            ((Layout)editor.Parent).Children.Remove(editor);
            page.FindByName<ContentView>("ProductEditorSlot").Content=editor;
            var list=page.FindByName<CollectionView>("ProductManagementList");
            // Virtualized rows must work without resolving a view-model ancestor.
            var row=(View)list.ItemTemplate.CreateContent();
            var product=new ShopProduct{Id=77,Name="待编辑商品",Description="原说明",Price=15.5m,AvailableStock=8,Published=false,
                CatalogTypeName="分类二",CatalogBrandName="品牌一",Tags=["标签二"],Barcode="0012345",SupplierId=7,SupplierName="原供货商"};
            row.BindingContext=product;
            var edit=Walk(row).OfType<Button>().Single(x=>x.Text=="编辑");
            ((IButtonController)edit).SendClicked();
            Assert.IsTrue(vm.IsEditing);Assert.IsTrue(editor.IsVisible);Assert.IsTrue(page.FindByName<ScrollView>("ProductEditorScroll").IsVisible);
            Assert.AreEqual(product.Name,vm.ProductName);Assert.AreEqual(product.Description,vm.Description);
            Assert.AreEqual(product.Price,decimal.Parse(vm.Price));Assert.AreEqual("库存模块未启用",vm.InventorySummary);Assert.IsFalse(vm.Published);
            Assert.AreEqual("分类二",vm.ProductCategoryName);Assert.AreEqual("品牌一",vm.ProductBrandName);
            CollectionAssert.AreEqual(product.Tags,vm.ProductTags);Assert.IsTrue(vm.CanEditImages);
            var supplierVisibility=page.FindByName<Switch>("SupplierSelectionVisibilitySwitch");var supplierArea=page.FindByName<VerticalStackLayout>("SupplierSelectionArea");
            Assert.IsFalse(supplierVisibility.IsToggled);Assert.IsFalse(supplierArea.IsVisible);supplierVisibility.IsToggled=true;Assert.IsTrue(supplierArea.IsVisible);
            var supplierPicker=page.FindByName<Picker>("SupplierPicker");
            Assert.AreEqual(7L,((eShop.Suppliers.SupplierOption)supplierPicker.SelectedItem).Id);
            Assert.AreEqual("原供货商",supplierPicker.Items[1]);supplierVisibility.IsToggled=false;Assert.IsFalse(supplierArea.IsVisible);Assert.AreEqual(7L,vm.SelectedSupplier.Id);
            var barcode=page.FindByName<Entry>("BarcodeEntry");Assert.AreEqual("0012345",barcode.Text);
            barcode.Text="0009876";Assert.AreEqual("0009876",vm.Barcode);
            vm.ProductName="已编辑商品";vm.Published=true;await vm.SaveCommand.ExecuteAsync(null);
            Assert.AreEqual(77,service.Saved!.Id);Assert.AreEqual("已编辑商品",service.Saved.Name);Assert.IsTrue(service.Saved.Published);Assert.AreEqual("0009876",service.Saved.Barcode);Assert.AreEqual(7L,service.Saved.SupplierId);
            vm.IsWorking=true;((IButtonController)edit).SendClicked();
            Assert.IsFalse(vm.IsEditing);StringAssert.Contains(vm.Message,"请稍后");vm.IsWorking=false;
            vm.CurrentShop=new ShopDirectoryEntry(12,"只读店铺","","",false);
            ((IButtonController)edit).SendClicked();Assert.IsFalse(vm.IsEditing);
        }
        finally{DispatcherProvider.SetCurrent(originalDispatcher);}
    }
    [TestMethod]
    public async Task ImagePreviewPreservesDraftAndIgnoresSortingGestures()
    {
        var originalDispatcher=DispatcherProvider.Current;DispatcherProvider.SetCurrent(new TestDispatcherProvider());
        try
        {
            var vm=new ShopWorkspaceViewModel(new ChoiceService(),null!,null!);
            vm.ApplyQueryAttributes(new Dictionary<string,object>{{"manage",true}});
            vm.CurrentShop=new ShopDirectoryEntry(12,"本店","","",true);var page=new ShopWorkspaceView(vm);
            await vm.AddCommand.ExecuteAsync(null);vm.ProductName="未保存商品";
            byte[] bytes=[0x89,0x50,0x4e,0x47,0x0d,0x0a,0x1a,0x0a];vm.AppendEditorPhotos([bytes,bytes]);
            var image=vm.EditorImages[1];var primary=vm.EditorImages[0];var content=page.Content;
            var thumbnail=Walk(page).OfType<Image>().Single(x=>ReferenceEquals(x.BindingContext,image)&&x.GestureRecognizers.OfType<DragGestureRecognizer>().Any());
            var tap=thumbnail.GestureRecognizers.OfType<TapGestureRecognizer>().Single();
            void Invoke(string method,object sender,object? args)=>typeof(ShopWorkspaceView).GetMethod(method,System.Reflection.BindingFlags.Instance|System.Reflection.BindingFlags.NonPublic)!.Invoke(page,[sender,args]);
            Invoke("OnProductImageTapped",tap,null);
            Assert.IsTrue(vm.IsImagePreviewVisible);Assert.AreSame(image.Source,vm.PreviewPhoto);
            StringAssert.Contains(vm.PreviewCaption,"第 2 张");
            var close=Walk(page).OfType<Button>().Single(x=>x.Text=="关闭预览");
            var zoom=Walk(page).OfType<Button>().Single(x=>x.Text=="放大");
            for(var i=0;i<20;i++)((IButtonController)zoom).SendClicked();
            Assert.AreEqual(5d,vm.PreviewZoom);
            vm.PreviewOffsetX=30;vm.ResetImagePreviewCommand.Execute(null);
            Assert.AreEqual(1d,vm.PreviewZoom);Assert.AreEqual(0d,vm.PreviewOffsetX);
            for(var i=0;i<20;i++)vm.ZoomImageOutCommand.Execute(null);
            Assert.AreEqual(1d,vm.PreviewZoom);
            ((IButtonController)close).SendClicked();
            Assert.IsFalse(vm.IsImagePreviewVisible);Assert.IsNull(vm.PreviewPhoto);
            Assert.AreSame(content,page.Content);Assert.AreEqual("未保存商品",vm.ProductName);
            Assert.AreSame(primary,vm.EditorImages[0]);Assert.IsTrue(primary.IsPrimary);Assert.AreSame(image,vm.EditorImages[1]);
            var drag=thumbnail.GestureRecognizers.OfType<DragGestureRecognizer>().Single();
            Invoke("OnImageDragStarting",drag,new DragStartingEventArgs());
            Invoke("OnProductImageTapped",tap,null);Assert.IsFalse(vm.IsImagePreviewVisible);
            Invoke("OnImageDragCompleted",drag,null);
            Invoke("OnProductImageTapped",tap,null);Assert.IsFalse(vm.IsImagePreviewVisible);
            vm.OpenImagePreview(image.Source,"编辑预览");vm.CancelEditCommand.Execute(null);
            Assert.IsFalse(vm.IsImagePreviewVisible);Assert.IsNull(vm.PreviewPhoto);
        }
        finally{DispatcherProvider.SetCurrent(originalDispatcher);}
    }
    [TestMethod]
    public async Task GalleryDragHandlersReorderOnlyInternalImagesAndClearHoverState()
    {
        var originalDispatcher=DispatcherProvider.Current;DispatcherProvider.SetCurrent(new TestDispatcherProvider());
        try
        {
            var vm=new ShopWorkspaceViewModel(new ChoiceService(),null!,null!);
            vm.ApplyQueryAttributes(new Dictionary<string,object>{{"manage",true}});
            vm.CurrentShop=new ShopDirectoryEntry(12,"本店","","",true);var page=new ShopWorkspaceView(vm);
            await vm.AddCommand.ExecuteAsync(null);
            byte[] bytes=[0x89,0x50,0x4e,0x47,0x0d,0x0a,0x1a,0x0a];vm.AppendEditorPhotos([bytes,bytes,bytes]);
            var first=vm.EditorImages[0];var last=vm.EditorImages[2];
            DragGestureRecognizer Drag(ProductEditorImage image)=>Walk(page).OfType<Image>().Single(x=>ReferenceEquals(x.BindingContext,image)&&x.GestureRecognizers.OfType<DragGestureRecognizer>().Any()).GestureRecognizers.OfType<DragGestureRecognizer>().Single();
            DropGestureRecognizer Drop(ProductEditorImage image)=>Walk(page).OfType<Border>().Single(x=>ReferenceEquals(x.BindingContext,image)&&x.GestureRecognizers.OfType<DropGestureRecognizer>().Any()).GestureRecognizers.OfType<DropGestureRecognizer>().Single();
            void Invoke(string method,object sender,object args)=>typeof(ShopWorkspaceView).GetMethod(method,System.Reflection.BindingFlags.Instance|System.Reflection.BindingFlags.NonPublic)!.Invoke(page,[sender,args]);
            var start=new DragStartingEventArgs();var package=start.Data;
            Invoke("OnImageDragStarting",Drag(last),start);Assert.IsFalse(start.Cancel);
            var over=new DragEventArgs(package);Invoke("OnImageDragOver",Drop(first),over);
            Assert.AreEqual(DataPackageOperation.Copy,over.AcceptedOperation);Assert.IsTrue(first.IsDropTarget);
            Invoke("OnImageDrop",Drop(first),new DropEventArgs(package.View));
            Assert.AreSame(last,vm.EditorImages[0]);Assert.IsTrue(first.IsPrimary);Assert.IsTrue(vm.EditorImages.All(x=>!x.IsDropTarget));
            var before=vm.EditorImages.Select(x=>x.ImageKey).ToArray();var external=new DataPackage();
            var externalOver=new DragEventArgs(external);Invoke("OnImageDragOver",Drop(first),externalOver);
            Assert.AreEqual(DataPackageOperation.None,externalOver.AcceptedOperation);
            Invoke("OnImageDrop",Drop(first),new DropEventArgs(external.View));
            CollectionAssert.AreEqual(before,vm.EditorImages.Select(x=>x.ImageKey).ToArray());
            var canceledStart=new DragStartingEventArgs();var canceledPackage=canceledStart.Data;Invoke("OnImageDragStarting",Drag(last),canceledStart);
            var oldTarget=Drop(first);vm.CancelEditCommand.Execute(null);
            Invoke("OnImageDrop",oldTarget,new DropEventArgs(canceledPackage.View));Assert.IsEmpty(vm.EditorImages);
        }
        finally{DispatcherProvider.SetCurrent(originalDispatcher);}
    }
    [TestMethod]
    public async Task GalleryMoveButtonChangesVisibleOrderWithoutChangingPrimary()
    {
        var originalDispatcher=DispatcherProvider.Current;DispatcherProvider.SetCurrent(new TestDispatcherProvider());
        try
        {
            var vm=new ShopWorkspaceViewModel(new ChoiceService(),null!,null!);
            vm.ApplyQueryAttributes(new Dictionary<string,object>{{"manage",true}});
            vm.CurrentShop=new ShopDirectoryEntry(12,"本店","","",true);var page=new ShopWorkspaceView(vm);
            await vm.AddCommand.ExecuteAsync(null);
            var visibility=page.FindByName<Switch>("ImageEditingVisibilitySwitch");var area=page.FindByName<VerticalStackLayout>("ImageEditingArea");
            Assert.IsFalse(visibility.IsToggled);Assert.IsFalse(area.IsVisible);visibility.IsToggled=true;Assert.IsTrue(area.IsVisible);
            byte[] bytes=[0x89,0x50,0x4e,0x47,0x0d,0x0a,0x1a,0x0a];vm.AppendEditorPhotos([bytes,bytes,bytes]);
            var first=vm.EditorImages[0];var second=vm.EditorImages[1];
            var button=Walk(page).OfType<Button>().Single(x=>x.Text=="后移"&&ReferenceEquals(x.BindingContext,first));
            ((IButtonController)button).SendClicked();
            Assert.AreSame(second,vm.EditorImages[0]);Assert.AreSame(first,vm.EditorImages[1]);Assert.IsTrue(first.IsPrimary);
            Assert.AreEqual(2,first.Position);Assert.IsFalse(second.CanMovePrevious);
            var order=vm.EditorImages.Select(x=>x.ImageKey).ToArray();visibility.IsToggled=false;Assert.IsFalse(area.IsVisible);Assert.HasCount(3,vm.EditorImages);
            visibility.IsToggled=true;Assert.IsTrue(area.IsVisible);CollectionAssert.AreEqual(order,vm.EditorImages.Select(x=>x.ImageKey).ToArray());Assert.IsTrue(first.IsPrimary);
        }
        finally{DispatcherProvider.SetCurrent(originalDispatcher);}
    }
    [TestMethod]
    public async Task EditorPickersAndTagCheckboxesUpdateDraftAndSurviveOptionReload()
    {
        var originalDispatcher=DispatcherProvider.Current;
        DispatcherProvider.SetCurrent(new TestDispatcherProvider());
        try
        {
            var service=new ChoiceService();var vm=new ShopWorkspaceViewModel(service,null!,null!);
            vm.ApplyQueryAttributes(new Dictionary<string,object>{{"manage",true}});
            vm.CurrentShop=new ShopDirectoryEntry(12,"本店","","",true);
            var page=new ShopWorkspaceView(vm);
            await vm.AddCommand.ExecuteAsync(null);
            var brandSwitch=page.FindByName<Switch>("BrandSelectionVisibilitySwitch");var tagSwitch=page.FindByName<Switch>("TagSelectionVisibilitySwitch");
            var brandArea=page.FindByName<Grid>("BrandSelectionArea");var tagArea=page.FindByName<FlexLayout>("TagSelectionArea");
            Assert.IsFalse(brandSwitch.IsToggled);Assert.IsFalse(tagSwitch.IsToggled);Assert.IsFalse(brandArea.IsVisible);Assert.IsFalse(tagArea.IsVisible);
            brandSwitch.IsToggled=true;tagSwitch.IsToggled=true;Assert.IsTrue(brandArea.IsVisible);Assert.IsTrue(tagArea.IsVisible);
            var categoryRow=(View)page.FindByName<CollectionView>("EditorCategoryTree").ItemTemplate.CreateContent();categoryRow.BindingContext=vm.EditorCategoryRows.Single(x=>x.Category.Name=="分类二");
            ((IButtonController)Walk(categoryRow).OfType<Button>().Single(x=>x.Text=="选择")).SendClicked();
            page.FindByName<Picker>("BrandPicker").SelectedIndex=0;
            foreach(var checkbox in Walk(page).OfType<CheckBox>().Where(x=>x.BindingContext is ProductTagChoice))checkbox.IsChecked=true;
            Assert.AreEqual("分类二",vm.ProductCategoryName);Assert.AreEqual("品牌一",vm.ProductBrandName);
            CollectionAssert.AreEquivalent(new[]{"标签一","标签二"},vm.ProductTags);
            await vm.LoadMetadataOptionsCommand.ExecuteAsync(null);
            Assert.IsTrue(vm.EditorCategoryRows.Single(x=>x.Category.Name=="分类二").IsSelected);
            Assert.AreEqual("品牌一",page.FindByName<Picker>("BrandPicker").SelectedItem);
            Assert.IsTrue(vm.TagOptions.All(x=>x.IsSelected));
            brandSwitch.IsToggled=false;tagSwitch.IsToggled=false;Assert.IsFalse(brandArea.IsVisible);Assert.IsFalse(tagArea.IsVisible);
            Assert.AreEqual("品牌一",vm.ProductBrandName);CollectionAssert.AreEquivalent(new[]{"标签一","标签二"},vm.ProductTags);
            vm.ProductName="表单商品";await vm.SaveCommand.ExecuteAsync(null);
            Assert.AreEqual("分类二",service.Saved!.CatalogTypeName);Assert.AreEqual("品牌一",service.Saved.CatalogBrandName);
            CollectionAssert.AreEquivalent(new[]{"标签一","标签二"},service.Saved.Tags);
            service.Saved.Id=3;await vm.EditCommand.ExecuteAsync(service.Saved);
            Assert.IsFalse(brandSwitch.IsToggled);Assert.IsFalse(tagSwitch.IsToggled);Assert.IsFalse(vm.IsCategoryTreeVisible);
            vm.ClearCategoryCommand.Execute(null);vm.ClearBrandCommand.Execute(null);vm.ClearTagsCommand.Execute(null);
            await vm.SaveCommand.ExecuteAsync(null);
            Assert.AreEqual("",service.Saved.CatalogTypeName);Assert.AreEqual("",service.Saved.CatalogBrandName);Assert.IsEmpty(service.Saved.Tags);
        }
        finally{DispatcherProvider.SetCurrent(originalDispatcher);}
    }
    private sealed class ChoiceService:IShopWorkspaceService
    {
        public ShopProduct? Saved;
        public List<ShopProduct> Rows=[];public bool FailDelete;public int DeleteCalls,DeletedShop,DeletedProduct;
        public bool FailPublication;public int PublicationCalls;
        public bool ManyCategories,FailFilterMetadata,HierarchicalCategories;
        private Task SetPublication(int id,bool published)
        {PublicationCalls++;if(FailPublication)throw new InvalidOperationException("状态切换失败");Rows.Single(x=>x.Id==id).Published=published;return Task.CompletedTask;}
        public Task UnpublishStoreProductAsync(int shopId,int productId,CancellationToken ct)=>SetPublication(productId,false);
        public Task PublishStoreProductAsync(int shopId,int productId,CancellationToken ct)=>SetPublication(productId,true);
        public Task<ShopMetadataFacetPage> GetShopMetadataAsync(int shopId,string kind,string search,int pageIndex,int pageSize,CancellationToken ct)
        {
            if(FailFilterMetadata)throw new HttpRequestException("offline");
            if(kind=="categories"&&HierarchicalCategories)return Task.FromResult(new ShopMetadataFacetPage(pageIndex,pageSize,3,new List<ShopMetadataFacet>{new("根分类",0,901,null,"根分类",0),new("子分类",0,902,901,"根分类 / 子分类",1),new("叶子分类",0,903,902,"根分类 / 子分类 / 叶子分类",2)}.Skip(pageIndex*pageSize).Take(pageSize).ToList()));
            var names=kind=="categories"?new[]{"分类一","分类二"}:kind=="brands"?new[]{"品牌一","品牌二"}:new[]{"标签一","标签二"};
            if(ManyCategories&&kind=="categories")names=Enumerable.Range(0,101).Select(x=>"分类"+x).ToArray();
            return Task.FromResult(new ShopMetadataFacetPage(pageIndex,pageSize,names.Length,names.Skip(pageIndex*pageSize).Take(pageSize).Select(x=>new ShopMetadataFacet(x,0)).ToList()));
        }
        public Task<List<ShopDirectoryEntry>> GetStoreDirectoryAsync(bool owned,CancellationToken ct)=>Task.FromResult(new List<ShopDirectoryEntry>());
        public int LastPage;public bool? LastFilter;
        public Task<ShopProductPage> GetStoreProductsAsync(int shopId,bool management,int page,string search,CancellationToken ct)=>GetStoreProductsAsync(shopId,management,page,search,ct,null);
        public Task<ShopProductPage> GetStoreProductsAsync(int shopId,bool management,int page,string search,CancellationToken ct,bool? published)
            =>GetStoreProductsAsync(shopId,management,page,search,ct,published,null,null,null);
        public Task<ShopProductPage> GetStoreProductsAsync(int shopId,bool management,int page,string search,CancellationToken ct,bool? published,string? category,string? brand,string? tag)
        {
            LastPage=page;LastFilter=published;
            var rows=Rows.Where(x=>(!published.HasValue||x.Published==published.Value)&&x.Name.StartsWith(search??"",StringComparison.Ordinal)
                &&(category is null||x.CatalogTypeName==category)&&(brand is null||x.CatalogBrandName==brand)&&(tag is null||x.Tags.Contains(tag))).ToList();
            return Task.FromResult(new ShopProductPage(page,20,rows.Count,rows.Skip(page*20).Take(20).ToList()));
        }
        public Task<ShopProduct> SaveStoreProductAsync(int shopId,ShopProduct product,CancellationToken ct){Saved=product;return Task.FromResult(new ShopProduct{Id=3});}
        public Task DeleteStoreProductAsync(int shopId,int productId,CancellationToken ct)
        {
            DeleteCalls++;DeletedShop=shopId;DeletedProduct=productId;
            if(FailDelete)throw new InvalidOperationException("删除失败，请重试。");
            Rows.RemoveAll(x=>x.Id==productId);return Task.CompletedTask;
        }
    }
    [TestMethod]
    public async Task TemplateRowClickFillsReparentedEditorAndClosesTemplatePicker()
    {
        var originalDispatcher=DispatcherProvider.Current;
        DispatcherProvider.SetCurrent(new TestDispatcherProvider());
        try
        {
            var vm=new ShopWorkspaceViewModel(new ChoiceService(),null!,null!);
            vm.ApplyQueryAttributes(new Dictionary<string,object>{{"manage",true}});
            vm.CurrentShop=new ShopDirectoryEntry(12,"本店","","",true);
            var page=new ShopWorkspaceView(vm);
            // Match the product-list page, where the editor is moved out of the legacy layout.
            var editor=page.FindByName<Border>("ProductEditor");
            ((Layout)editor.Parent).Children.Remove(editor);
            page.FindByName<ContentView>("ProductEditorSlot").Content=editor;
            await vm.AddCommand.ExecuteAsync(null);
            Assert.IsTrue(vm.CanCopyPlatformTemplate, vm.Message);
            vm.IsTemplatePickerVisible=true;
            var template=new CatalogItem{Id=88,Name="模板商品",Description="商品说明",Price=12.5m,PictureUri="template.png"};
            vm.PlatformTemplates.Add(template);
            var button=Walk(page).OfType<Button>().Single(x=>x.Text=="复制到商品表单");
            ((IButtonController)button).SendClicked();
            Assert.AreEqual("模板商品",vm.ProductName);Assert.AreEqual("商品说明",vm.Description);
            Assert.AreEqual(12.5m,decimal.Parse(vm.Price));Assert.IsFalse(Walk(editor).OfType<Label>().Any(x=>x.Text=="库存（整数）"));
            Assert.AreEqual("template.png",vm.CopiedTemplatePictureUri);
            Assert.IsFalse(vm.IsTemplatePickerVisible);Assert.IsTrue(vm.IsEditing);
        }
        finally{DispatcherProvider.SetCurrent(originalDispatcher);}
    }
    private static IEnumerable<IVisualTreeElement> Walk(IVisualTreeElement root)
        =>new[]{root}.Concat(root.GetVisualChildren().SelectMany(Walk));
    private sealed class TestDispatcherProvider:IDispatcherProvider
    {
        public IDispatcher GetForCurrentThread()=>new TestDispatcher();
    }
    private sealed class TestDispatcher:IDispatcher
    {
        public bool IsDispatchRequired=>false;
        public bool Dispatch(Action action){action();return true;}
        public bool DispatchDelayed(TimeSpan delay,Action action){action();return true;}
        public IDispatcherTimer CreateTimer()=>throw new NotSupportedException();
    }
}
