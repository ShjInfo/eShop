using ClientApp.UnitTests.Mocks;
using eShop.ClientApp.Models.Catalog;
using eShop.ClientApp.Services.Identity;
using eShop.ClientApp.Services.Shops;

namespace ClientApp.UnitTests.ViewModels;
[TestClass]
public class ShopWorkspaceTests
{
    [TestMethod]
    public async Task ProductPricePreviewUsesHighestEligibleTierAndRestoresSavedConfiguration()
    {
        var stores = new Stores { AttributeDefinitions = [new(17,"材质",0,"棉；麻")] };
        var vm = new ShopWorkspaceViewModel(stores, new Dialogs(), new MockNavigationService());
        vm.ApplyQueryAttributes(new Dictionary<string, object> { ["manage"] = true, ["shopId"] = 12 });
        await vm.InitializeAsync();
        await vm.AddCommand.ExecuteAsync(null);
        Assert.IsFalse(vm.IsVariantEditorVisible);
        Assert.IsTrue(vm.AllowsCoupons);
        vm.AllowsCoupons = false;
        Assert.IsFalse(vm.AllowsComments);
        Assert.IsFalse(vm.AllowsRatings);
        Assert.IsFalse(vm.IsCommentSettingsVisible);
        vm.AllowsComments = true;
        vm.IsCommentSettingsVisible = true;
        vm.AllowsRatings = true;
        vm.IsCommentSettingsVisible = false;
        vm.ProductName = "阶梯价商品";
        vm.Price = "100";

        vm.AddVariantValueCommand.Execute(null);
        var color = vm.VariantValues.Single();
        color.Attribute = "颜色";
        color.Value = "蓝色";
        color.Adjustment = "5";
        color.IsSelected = true;
        vm.AddVariantValueCommand.Execute(null);
        var size = vm.VariantValues.Last();
        size.Attribute = "尺寸";
        size.Value = "大号";
        size.Adjustment = "10";
        size.IsSelected = true;
        vm.AddVariantCombinationCommand.Execute(null);
        var combination = vm.VariantCombinations.Single();
        combination.Adjustment = "-2";
        Assert.AreEqual(113m, combination.EffectivePrice);
        vm.RemoveVariantValueCommand.Execute(color);
        Assert.HasCount(2, vm.VariantValues);

        vm.AddQuantityPriceCommand.Execute(null);
        vm.QuantityPrices.Single().MinimumQuantity = "20";
        vm.QuantityPrices.Single().UnitPrice = "70";
        vm.AddQuantityPriceCommand.Execute(null);
        vm.QuantityPrices.Last().MinimumQuantity = "10";
        vm.QuantityPrices.Last().UnitPrice = "80";
        vm.PreviewQuantity = "9";
        Assert.AreEqual(113m, combination.EffectivePrice);
        vm.PreviewQuantity = "10";
        Assert.AreEqual(93m, combination.EffectivePrice);
        vm.PreviewQuantity = "20";
        Assert.AreEqual(83m, combination.EffectivePrice);

        var offerDate = new DateTime(2026, 11, 9);
        vm.HasOffer = true;
        vm.OfferStartDate = vm.OfferEndDate = vm.OfferPreviewDate = offerDate;
        vm.OfferStartTime = TimeSpan.FromHours(10);
        vm.OfferEndTime = TimeSpan.FromHours(11);
        vm.OfferPercentage = "20";
        vm.OfferPreviewTime = TimeSpan.FromHours(9);
        Assert.AreEqual(83m, combination.EffectivePrice);
        vm.OfferPreviewTime = vm.OfferStartTime;
        Assert.AreEqual(56m, vm.PreviewOfferPrice);
        Assert.AreEqual(66.4m, combination.EffectivePrice);
        vm.OfferDiscountMode = 1;
        vm.OfferAmount = "75";
        Assert.AreEqual(0m, vm.PreviewOfferPrice);
        Assert.AreEqual(8m, combination.EffectivePrice);
        vm.OfferPreviewTime = vm.OfferEndTime;
        Assert.AreEqual(83m, combination.EffectivePrice);

        vm.AddVariantValueCommand.Execute(null);
        var finish = vm.VariantValues.Last();
        finish.Attribute = "表面";
        finish.Value = "亮面； ； 哑光；";
        finish.Adjustment = "3";
        vm.SelectedAttributeDefinition = vm.AttributeDefinitions.Single();
        vm.AttachAttributeDefinitionCommand.Execute(null);
        var material = vm.VariantValues.First(value => value.Attribute == "材质");
        material.Settings.Required = true;
        material.Settings.Control = 4;
        material.Adjustment = "2";
        await vm.SaveCommand.ExecuteAsync(null);
        var linked = stores.Saved!.Variants.Values.Where(value => value.DefinitionId == 17).ToArray();
        CollectionAssert.AreEqual(new[] { "棉", "麻" }, linked.Select(value => value.Value).ToArray());
        Assert.IsTrue(linked.All(value => value.Required && value.Control == 4));
        Assert.AreEqual(2m, linked[0].PriceAdjustment);
        Assert.AreEqual(0m, linked[1].PriceAdjustment);
        var finishOptions = stores.Saved!.Variants.Values.Where(value => value.Attribute == "表面").ToArray();
        CollectionAssert.AreEqual(new[] { "亮面", "哑光" }, finishOptions.Select(value => value.Value).ToArray());
        Assert.AreEqual(2, finishOptions.Select(value => value.Id).Distinct().Count());
        Assert.IsTrue(finishOptions.All(value => value.PriceAdjustment == 3m));
        Assert.HasCount(2, stores.Saved!.Variants.QuantityPrices);
        Assert.AreEqual(75m, stores.Saved.Variants.Offer.Discount);
        Assert.AreEqual(false, stores.Saved.Variants.AllowsCoupons);
        Assert.AreEqual(true, stores.Saved.Variants.AllowsComments);
        Assert.AreEqual(true, stores.Saved.Variants.AllowsRatings);
        stores.Saved.Id = 3;
        await vm.EditCommand.ExecuteAsync(stores.Saved);
        var linkedDrafts = vm.VariantValues.Where(value => value.Settings.DefinitionId == 17).ToArray();
        Assert.AreSame(linkedDrafts[0].Settings, linkedDrafts[1].Settings);
        Assert.AreEqual("1", vm.PreviewQuantity);
        Assert.IsTrue(vm.HasOffer);
        Assert.IsTrue(vm.IsFixedAmountOffer);
        Assert.IsFalse(vm.AllowsCoupons);
        Assert.IsTrue(vm.AllowsComments);
        Assert.IsTrue(vm.AllowsRatings);
        Assert.IsFalse(vm.IsCommentSettingsVisible);
        vm.OfferPreviewDate = offerDate;
        vm.OfferPreviewTime = vm.OfferEndTime;
        Assert.AreEqual(113m, vm.VariantCombinations.Single().EffectivePrice);
        vm.PreviewQuantity = "21";
        Assert.AreEqual(83m, vm.VariantCombinations.Single().EffectivePrice);
    }

    [TestMethod]
    public async Task EditorCategoryTreeRetainsSelectionAcrossCollapseRefreshSaveAndEdit()
    {
        var stores=new Stores();stores.Metadata["categories"]=[new("服饰",0,101,null,"服饰",0),new("女装",0,102,101,"服饰 / 女装",1),new("连衣裙",0,103,102,"服饰 / 女装 / 连衣裙",2),new("家居",0,201,null,"家居",0)];
        var vm=new ShopWorkspaceViewModel(stores,new Dialogs(),new MockNavigationService());vm.ApplyQueryAttributes(new Dictionary<string,object>{{"manage",true},{"shopId",12}});await vm.InitializeAsync();await vm.AddCommand.ExecuteAsync(null);
        Assert.HasCount(4,vm.EditorCategoryRows);Assert.AreEqual(2,vm.EditorCategoryRows.Single(x=>x.Category.Id==103).Depth);Assert.IsNull(vm.SelectedCategoryChoice);
        vm.ProductName="分类树商品";var originalRows=vm.EditorCategoryRows.ToArray();vm.SelectEditorCategoryCommand.Execute(vm.EditorCategoryRows.Single(x=>x.Category.Id==103));
        Assert.AreEqual("连衣裙",vm.ProductCategoryName);Assert.AreEqual("服饰 / 女装 / 连衣裙",vm.SelectedCategoryChoice.Path);CollectionAssert.AreEqual(originalRows,vm.EditorCategoryRows.ToArray());Assert.HasCount(1,vm.EditorCategoryRows.Where(x=>x.IsSelected).ToList());
        vm.ToggleEditorCategoryCommand.Execute(vm.EditorCategoryRows.Single(x=>x.Category.Id==101));Assert.HasCount(2,vm.EditorCategoryRows);Assert.AreEqual("连衣裙",vm.ProductCategoryName);
        await vm.LoadMetadataOptionsCommand.ExecuteAsync(null);Assert.HasCount(2,vm.EditorCategoryRows);Assert.AreEqual("连衣裙",vm.ProductCategoryName);Assert.AreEqual("分类树商品",vm.ProductName);
        vm.ToggleEditorCategoryCommand.Execute(vm.EditorCategoryRows.Single(x=>x.Category.Id==101));Assert.HasCount(4,vm.EditorCategoryRows);Assert.IsTrue(vm.EditorCategoryRows.Single(x=>x.Category.Id==103).IsSelected);
        vm.ClearCategoryCommand.Execute(null);Assert.IsNull(vm.SelectedCategoryChoice);Assert.IsFalse(vm.EditorCategoryRows.Any(x=>x.IsSelected));
        vm.IsWorking=true;vm.SelectEditorCategoryCommand.Execute(vm.EditorCategoryRows.Single(x=>x.Category.Id==102));Assert.AreEqual("",vm.ProductCategoryName);vm.IsWorking=false;
        vm.SelectEditorCategoryCommand.Execute(vm.EditorCategoryRows.Single(x=>x.Category.Id==103));await vm.SaveCommand.ExecuteAsync(null);Assert.AreEqual("连衣裙",stores.Saved!.CatalogTypeName);
        stores.Saved.Id=3;await vm.EditCommand.ExecuteAsync(stores.Saved);Assert.IsTrue(vm.EditorCategoryRows.Single(x=>x.Category.Id==103).IsSelected);Assert.AreEqual("服饰 / 女装 / 连衣裙",vm.SelectedCategoryChoice.Path);
        vm.CancelEditCommand.Execute(null);await vm.AddCommand.ExecuteAsync(null);Assert.IsNull(vm.SelectedCategoryChoice);Assert.IsFalse(vm.EditorCategoryRows.Any(x=>x.IsSelected));
        var stale=vm.EditorCategoryRows.Single(x=>x.Category.Id==103);vm.CurrentShop=new ShopDirectoryEntry(25,"其他店","","",true);Assert.IsEmpty(vm.EditorCategoryRows);Assert.IsEmpty(vm.CategoryChoices);vm.SelectEditorCategoryCommand.Execute(stale);Assert.IsNull(vm.SelectedCategoryChoice);
    }

    [TestMethod]
    public async Task PreviewWheelKeepsImagePointUnderCursorAndClampsOffsets()
    {
        var stores=new Stores();var vm=new ShopWorkspaceViewModel(stores,new Dialogs(),new MockNavigationService());
        vm.ApplyQueryAttributes(new Dictionary<string,object>{{"manage",true},{"shopId",12}});await vm.InitializeAsync();
        var product=new ShopProduct{Id=77,Name="指针缩放商品",Picture=[137,80,78,71,13,10,26,10]};vm.Products.Add(product);await vm.OpenProductImagePreview(product);
        void CheckAnchor(int delta,double x,double y)
        {
            var localX=(x-400-vm.PreviewOffsetX)/vm.PreviewZoom;var localY=(y-300-vm.PreviewOffsetY)/vm.PreviewZoom;
            Assert.IsTrue(vm.HandleImagePreviewWheel(delta,x,y,800,600));
            Assert.AreEqual(x-400,localX*vm.PreviewZoom+vm.PreviewOffsetX,0.000001);
            Assert.AreEqual(y-300,localY*vm.PreviewZoom+vm.PreviewOffsetY,0.000001);
        }
        CheckAnchor(120,600,150);Assert.AreEqual(1.5d,vm.PreviewZoom);Assert.AreEqual(-100d,vm.PreviewOffsetX);Assert.AreEqual(75d,vm.PreviewOffsetY);
        CheckAnchor(-120,600,150);Assert.AreEqual(1d,vm.PreviewZoom);Assert.AreEqual(0d,vm.PreviewOffsetX,0.000001);Assert.AreEqual(0d,vm.PreviewOffsetY,0.000001);
        vm.PreviewZoom=2;vm.PreviewOffsetX=50;vm.PreviewOffsetY=-20;CheckAnchor(120,600,250);CheckAnchor(-120,600,250);
        Assert.AreEqual(50d,vm.PreviewOffsetX,0.000001);Assert.AreEqual(-20d,vm.PreviewOffsetY,0.000001);
        vm.ResetImagePreviewCommand.Execute(null);CheckAnchor(120,0,600);Assert.AreEqual(200d,vm.PreviewOffsetX);Assert.AreEqual(-150d,vm.PreviewOffsetY);
        CheckAnchor(-120,0,600);Assert.AreEqual(0d,vm.PreviewOffsetX,0.000001);Assert.AreEqual(0d,vm.PreviewOffsetY,0.000001);
        Assert.IsFalse(vm.HandleImagePreviewWheel(120,-1,200,800,600));Assert.IsFalse(vm.HandleImagePreviewWheel(120,double.NaN,200,800,600));Assert.AreEqual(1d,vm.PreviewZoom);
        vm.PreviewZoom=2;vm.PreviewOffsetX=400;vm.PreviewOffsetY=300;vm.HandleImagePreviewWheel(-120,0,0,800,600);
        Assert.AreEqual(200d,vm.PreviewOffsetX);Assert.AreEqual(150d,vm.PreviewOffsetY);
        vm.HandleImagePreviewWheel(int.MinValue,400,300,800,600);Assert.AreEqual(1d,vm.PreviewZoom);Assert.AreEqual(0d,vm.PreviewOffsetX);Assert.AreEqual(0d,vm.PreviewOffsetY);
        vm.HandleImagePreviewWheel(int.MaxValue,700,400,800,600);var oldX=vm.PreviewOffsetX;var oldY=vm.PreviewOffsetY;
        vm.HandleImagePreviewWheel(120,100,100,800,600);Assert.AreEqual(5d,vm.PreviewZoom);Assert.AreEqual(oldX,vm.PreviewOffsetX);Assert.AreEqual(oldY,vm.PreviewOffsetY);
        vm.CloseImagePreviewCommand.Execute(null);Assert.IsFalse(vm.HandleImagePreviewWheel(120,400,300,800,600));Assert.AreEqual(0,stores.Saves);
    }

    [TestMethod]
    public async Task PreviewMouseWheelZoomsWithinLimitsAndOnlyWhenVisible()
    {
        var stores=new Stores();var vm=new ShopWorkspaceViewModel(stores,new Dialogs(),new MockNavigationService());
        vm.ApplyQueryAttributes(new Dictionary<string,object>{{"manage",true},{"shopId",12}});await vm.InitializeAsync();
        Assert.IsFalse(vm.HandleImagePreviewWheel(120));Assert.AreEqual(1d,vm.PreviewZoom);
        var product=new ShopProduct{Id=77,Name="滚轮预览商品",Picture=[137,80,78,71,13,10,26,10]};vm.Products.Add(product);await vm.OpenProductImagePreview(product);
        Assert.IsFalse(vm.HandleImagePreviewWheel(0));Assert.IsTrue(vm.HandleImagePreviewWheel(120));Assert.AreEqual(1.5d,vm.PreviewZoom);
        Assert.IsTrue(vm.HandleImagePreviewWheel(60));Assert.AreEqual(1.75d,vm.PreviewZoom);
        vm.PreviewOffsetX=20;vm.PreviewOffsetY=10;Assert.IsTrue(vm.HandleImagePreviewWheel(-120));Assert.AreEqual(1.25d,vm.PreviewZoom);Assert.AreEqual(0d,vm.PreviewOffsetX);Assert.AreEqual(0d,vm.PreviewOffsetY);
        vm.HandleImagePreviewWheel(int.MaxValue);Assert.AreEqual(5d,vm.PreviewZoom);vm.HandleImagePreviewWheel(int.MinValue);Assert.AreEqual(1d,vm.PreviewZoom);
        vm.CloseImagePreviewCommand.Execute(null);Assert.IsFalse(vm.HandleImagePreviewWheel(120));Assert.IsFalse(vm.IsImagePreviewVisible);Assert.IsFalse(vm.IsEditing);Assert.AreEqual(0,stores.Saves);
    }

    [TestMethod]
    public async Task PreviewKeyboardNavigatesOnlyWhileVisibleAndEscapeCancelsLoading()
    {
        var stores=new Stores();var vm=new ShopWorkspaceViewModel(stores,new Dialogs(),new MockNavigationService());
        vm.ApplyQueryAttributes(new Dictionary<string,object>{{"manage",true},{"shopId",12}});await vm.InitializeAsync();
        Assert.IsFalse(await vm.HandleImagePreviewKeyAsync("Left"));Assert.IsFalse(await vm.HandleImagePreviewKeyAsync("Right"));Assert.IsFalse(await vm.HandleImagePreviewKeyAsync("Escape"));
        byte[] png=[137,80,78,71,13,10,26,10];var keys=new[]{Guid.NewGuid(),Guid.NewGuid()};
        stores.GalleryRows=[new(keys[0],true,0),new(keys[1],false,1)];stores.GalleryBytes[keys[1]]=png;
        var product=new ShopProduct{Id=77,Name="键盘预览商品",Picture=png};vm.Products.Add(product);await vm.OpenProductImagePreview(product);
        Assert.IsFalse(await vm.HandleImagePreviewKeyAsync("Enter"));Assert.IsTrue(await vm.HandleImagePreviewKeyAsync("Left"));Assert.AreEqual("1 / 2",vm.PreviewPosition);
        vm.ZoomImageInCommand.Execute(null);Assert.IsTrue(await vm.HandleImagePreviewKeyAsync("Right"));Assert.AreEqual("2 / 2",vm.PreviewPosition);Assert.AreEqual(1d,vm.PreviewZoom);
        Assert.IsTrue(await vm.HandleImagePreviewKeyAsync("Right"));Assert.AreEqual("2 / 2",vm.PreviewPosition);
        Assert.IsTrue(await vm.HandleImagePreviewKeyAsync("Left"));Assert.AreEqual("1 / 2",vm.PreviewPosition);
        Assert.IsTrue(await vm.HandleImagePreviewKeyAsync("Escape"));Assert.IsFalse(vm.IsImagePreviewVisible);Assert.IsNull(vm.PreviewPhoto);
        Assert.IsFalse(await vm.HandleImagePreviewKeyAsync("Right"));Assert.IsFalse(vm.IsEditing);Assert.IsFalse(product.IsExpanded);
        var pending=new TaskCompletionSource<List<ProductGalleryImage>>();stores.PendingPreviewGallery=pending;var opening=vm.OpenProductImagePreview(product);
        Assert.IsTrue(vm.IsPreviewLoading);Assert.IsTrue(await vm.HandleImagePreviewKeyAsync("Escape"));Assert.IsFalse(vm.IsImagePreviewVisible);
        pending.SetResult(stores.GalleryRows);await opening;Assert.IsFalse(vm.IsImagePreviewVisible);Assert.IsNull(vm.PreviewPhoto);Assert.AreEqual(0,stores.Saves);
    }

    [TestMethod]
    public async Task PreviewNavigatesProductGalleryAndEditorDraftWithoutSaving()
    {
        var stores=new Stores();var vm=new ShopWorkspaceViewModel(stores,new Dialogs(),new MockNavigationService());
        vm.ApplyQueryAttributes(new Dictionary<string,object>{{"manage",true},{"shopId",12}});await vm.InitializeAsync();
        var keys=Enumerable.Range(0,3).Select(_=>Guid.NewGuid()).ToArray();byte[] png=[137,80,78,71,13,10,26,10];
        stores.GalleryRows=[new(keys[2],false,2),new(keys[0],false,0),new(keys[1],true,1)];foreach(var key in keys)stores.GalleryBytes[key]=png;
        var product=new ShopProduct{Id=77,Name="多图商品",Picture=png};vm.Products.Add(product);
        await vm.OpenProductImagePreview(product);Assert.AreEqual("2 / 3",vm.PreviewPosition);Assert.IsTrue(vm.CanPreviousPreviewImage);Assert.IsTrue(vm.CanNextPreviewImage);
        vm.ZoomImageInCommand.Execute(null);vm.PreviewOffsetX=20;await vm.NextPreviewImageCommand.ExecuteAsync(null);
        Assert.AreEqual("3 / 3",vm.PreviewPosition);Assert.IsFalse(vm.CanNextPreviewImage);Assert.AreEqual(1d,vm.PreviewZoom);Assert.AreEqual(0d,vm.PreviewOffsetX);
        Assert.AreEqual(12,stores.PreviewShop);Assert.AreEqual(77,stores.PreviewProduct);Assert.AreEqual(keys[2],stores.PreviewKey);
        await vm.NextPreviewImageCommand.ExecuteAsync(null);Assert.AreEqual("3 / 3",vm.PreviewPosition);
        await vm.PreviousPreviewImageCommand.ExecuteAsync(null);Assert.AreEqual("2 / 3",vm.PreviewPosition);
        stores.FailPreviewPhoto=true;var original=vm.PreviewPhoto;await vm.PreviousPreviewImageCommand.ExecuteAsync(null);
        Assert.AreEqual("2 / 3",vm.PreviewPosition);Assert.AreSame(original,vm.PreviewPhoto);StringAssert.Contains(vm.PreviewMessage,"重试");
        stores.FailPreviewPhoto=false;await vm.PreviousPreviewImageCommand.ExecuteAsync(null);Assert.AreEqual("1 / 3",vm.PreviewPosition);Assert.IsFalse(vm.CanPreviousPreviewImage);
        vm.CloseImagePreviewCommand.Execute(null);Assert.IsFalse(vm.CanNextPreviewImage);Assert.AreEqual("",vm.PreviewPosition);
        await vm.AddCommand.ExecuteAsync(null);vm.ProductName="未保存的多图商品";vm.AppendEditorPhotos([png,png,png]);var draft=vm.EditorImages.ToArray();
        vm.OpenImagePreview(draft[1].Source,"编辑预览");Assert.AreEqual("2 / 3",vm.PreviewPosition);
        await vm.PreviousPreviewImageCommand.ExecuteAsync(null);Assert.AreSame(draft[0].Source,vm.PreviewPhoto);
        await vm.NextPreviewImageCommand.ExecuteAsync(null);Assert.AreSame(draft[1].Source,vm.PreviewPhoto);
        CollectionAssert.AreEqual(draft,vm.EditorImages.ToArray());Assert.IsTrue(draft[0].IsPrimary);Assert.AreEqual(0,stores.Saves);Assert.AreEqual(0,stores.Uploads);
    }
    [TestMethod]
    public async Task ReopeningPreviewIgnoresLateGalleryAndPhotoResponses()
    {
        var stores=new Stores();var vm=new ShopWorkspaceViewModel(stores,new Dialogs(),new MockNavigationService());
        vm.ApplyQueryAttributes(new Dictionary<string,object>{{"manage",true},{"shopId",12}});await vm.InitializeAsync();
        byte[] png=[137,80,78,71,13,10,26,10];var first=new ShopProduct{Id=1,Name="商品甲",Picture=png};var second=new ShopProduct{Id=2,Name="商品乙",Picture=png};vm.Products.Add(first);vm.Products.Add(second);
        var pending=new TaskCompletionSource<List<ProductGalleryImage>>();stores.PendingPreviewGallery=pending;var opening=vm.OpenProductImagePreview(first);
        Assert.IsTrue(vm.IsPreviewLoading);vm.CloseImagePreviewCommand.Execute(null);stores.PendingPreviewGallery=null;
        await vm.OpenProductImagePreview(second);var photo=vm.PreviewPhoto;pending.SetResult([new(Guid.NewGuid(),true,0),new(Guid.NewGuid(),false,1)]);await opening;
        Assert.AreSame(photo,vm.PreviewPhoto);StringAssert.Contains(vm.PreviewCaption,"商品乙");Assert.AreEqual("1 / 1",vm.PreviewPosition);
        stores.GalleryRows=[new(Guid.NewGuid(),true,0),new(Guid.NewGuid(),false,1)];await vm.OpenProductImagePreview(first);
        var pendingPhoto=new TaskCompletionSource<byte[]>();stores.PendingPreviewPhoto=pendingPhoto;var moving=vm.NextPreviewImageCommand.ExecuteAsync(null);
        Assert.IsTrue(vm.IsPreviewLoading);Assert.IsFalse(vm.CanNextPreviewImage);vm.CloseImagePreviewCommand.Execute(null);
        stores.GalleryRows=[];stores.PendingPreviewPhoto=null;await vm.OpenProductImagePreview(second);photo=vm.PreviewPhoto;
        pendingPhoto.SetResult(png);await moving;Assert.AreSame(photo,vm.PreviewPhoto);StringAssert.Contains(vm.PreviewCaption,"商品乙");Assert.AreEqual("1 / 1",vm.PreviewPosition);Assert.IsFalse(vm.IsPreviewLoading);
        vm.CloseImagePreviewCommand.Execute(null);Assert.IsNull(vm.PreviewPhoto);Assert.IsFalse(vm.IsImagePreviewVisible);
    }

    [TestMethod]
    public async Task BlockedDeletionOffersUnpublishAndPreservesProductData()
    {
        foreach(var reason in new[]{"仍有库存","已有订单记录","仍在客户购物车中"})
        {
            var stores=new Stores{DeleteError=new ShopProductDeletionBlockedException(reason)};
            var dialogs=new Dialogs();var vm=new ShopWorkspaceViewModel(stores,dialogs,new MockNavigationService());
            vm.ApplyQueryAttributes(new Dictionary<string,object>{{"manage",true},{"shopId",12}});await vm.InitializeAsync();
            var product=new ShopProduct{Id=77,Name="占用商品",AvailableStock=5,Published=true};
            await vm.DeleteCommand.ExecuteAsync(product);
            Assert.AreEqual(2,dialogs.Prompts.Count);Assert.AreEqual("下架",dialogs.Prompts[1].Accept);Assert.AreEqual("取消",dialogs.Prompts[1].Cancel);
            StringAssert.Contains(dialogs.Prompts[1].Message,reason);Assert.AreEqual(1,stores.Unpublishes);Assert.AreEqual(77,stores.UnpublishedProduct);
            Assert.AreEqual(12,stores.LastShop);Assert.AreEqual(0,stores.Saves);Assert.AreEqual(5,product.AvailableStock);
            Assert.AreEqual("商品已下架。",vm.Message);Assert.IsFalse(vm.IsWorking);
        }
    }
    [TestMethod]
    public async Task CancelingUnpublishAndOtherDeleteErrorsNeverChangePublication()
    {
        var stores=new Stores{DeleteError=new ShopProductDeletionBlockedException("已有订单记录")};
        var dialogs=new Dialogs();dialogs.Answers.Enqueue(true);dialogs.Answers.Enqueue(false);
        var vm=new ShopWorkspaceViewModel(stores,dialogs,new MockNavigationService());
        vm.ApplyQueryAttributes(new Dictionary<string,object>{{"manage",true},{"shopId",12}});await vm.InitializeAsync();
        var product=new ShopProduct{Id=77,Published=true};await vm.DeleteCommand.ExecuteAsync(product);
        Assert.AreEqual(0,stores.Unpublishes);Assert.IsTrue(product.Published);Assert.AreEqual("已有订单记录",vm.Message);
        stores.DeleteError=new InvalidOperationException("权限不足");dialogs.Prompts.Clear();
        await vm.DeleteCommand.ExecuteAsync(product);Assert.AreEqual(1,dialogs.Prompts.Count);Assert.AreEqual(0,stores.Unpublishes);Assert.AreEqual("权限不足",vm.Message);
        stores.DeleteError=new ShopProductDeletionBlockedException("仍有库存");stores.UnpublishError=new HttpRequestException("下架失败");
        await vm.DeleteCommand.ExecuteAsync(product);Assert.AreEqual("下架失败",vm.Message);Assert.IsTrue(product.Published);Assert.IsFalse(vm.IsWorking);
    }
    private static byte[] PngPhoto()=>[0x89,0x50,0x4e,0x47,0x0d,0x0a,0x1a,0x0a,1];
    [TestMethod]
    public async Task DragOrderSavesWithoutChangingPrimaryOrReuploadingExistingImages()
    {
        var stores=new Stores();var vm=new ShopWorkspaceViewModel(stores,new Dialogs(),new MockNavigationService());
        vm.ApplyQueryAttributes(new Dictionary<string,object>{{"manage",true},{"shopId",12}});
        await vm.InitializeAsync();await vm.AddCommand.ExecuteAsync(null);vm.ProductName="拖拽排序";
        vm.AppendEditorPhotos([PngPhoto(),PngPhoto(),PngPhoto()]);var main=vm.EditorImages[0];var last=vm.EditorImages[2];
        vm.MovePhotoTo(last,main);Assert.AreSame(last,vm.EditorImages[0]);Assert.IsTrue(main.IsPrimary);
        await vm.SaveCommand.ExecuteAsync(null);var savedOrder=stores.Selection!.ImageKeys.ToArray();
        stores.Saved!.Id=3;await vm.EditCommand.ExecuteAsync(stores.Saved);
        CollectionAssert.AreEqual(savedOrder,vm.EditorImages.Select(x=>x.ImageKey).ToArray());
        vm.MovePhotoTo(vm.EditorImages[0],vm.EditorImages[2]);
        CollectionAssert.AreEqual(new[]{1,2,3},vm.EditorImages.Select(x=>x.Position).ToArray());
        await vm.SaveCommand.ExecuteAsync(null);
        Assert.AreEqual(3,stores.Uploads);Assert.AreEqual(main.ImageKey,stores.Selection.PrimaryKey);
    }
    [TestMethod]
    public async Task ImageOrderSavesAndReloadsIndependentlyOfPrimaryWithoutReupload()
    {
        var stores=new Stores();var vm=new ShopWorkspaceViewModel(stores,new Dialogs(),new MockNavigationService());
        vm.ApplyQueryAttributes(new Dictionary<string,object>{{"manage",true},{"shopId",12}});
        await vm.InitializeAsync();await vm.AddCommand.ExecuteAsync(null);vm.ProductName="排序商品";
        vm.AppendEditorPhotos([PngPhoto(),PngPhoto(),PngPhoto()]);var first=vm.EditorImages[0];var main=vm.EditorImages[1];var third=vm.EditorImages[2];
        vm.SetPrimaryPhotoCommand.Execute(main);vm.MovePhotoPreviousCommand.Execute(third);vm.MovePhotoPreviousCommand.Execute(third);
        CollectionAssert.AreEqual(new[]{third.ImageKey,first.ImageKey,main.ImageKey},vm.EditorImages.Select(x=>x.ImageKey).ToArray());
        Assert.IsTrue(main.IsPrimary);Assert.IsFalse(third.CanMovePrevious);Assert.IsFalse(main.CanMoveNext);
        CollectionAssert.AreEqual(new[]{1,2,3},vm.EditorImages.Select(x=>x.Position).ToArray());
        vm.MovePhotoPreviousCommand.Execute(third);vm.MovePhotoNextCommand.Execute(main);
        await vm.SaveCommand.ExecuteAsync(null);
        CollectionAssert.AreEqual(new[]{third.ImageKey,first.ImageKey,main.ImageKey},stores.Selection!.ImageKeys);
        Assert.AreEqual(main.ImageKey,stores.Selection.PrimaryKey);Assert.AreEqual(3,stores.Uploads);
        stores.Saved!.Id=3;await vm.EditCommand.ExecuteAsync(stores.Saved);
        CollectionAssert.AreEqual(stores.Selection.ImageKeys,vm.EditorImages.Select(x=>x.ImageKey).ToArray());
        vm.MovePhotoNextCommand.Execute(vm.EditorImages[0]);vm.CancelEditCommand.Execute(null);await vm.EditCommand.ExecuteAsync(stores.Saved);
        CollectionAssert.AreEqual(stores.Selection.ImageKeys,vm.EditorImages.Select(x=>x.ImageKey).ToArray());
        vm.MovePhotoNextCommand.Execute(vm.EditorImages[0]);await vm.SaveCommand.ExecuteAsync(null);Assert.AreEqual(3,stores.Uploads);
        CollectionAssert.AreEqual(new[]{first.ImageKey,third.ImageKey,main.ImageKey},stores.Selection.ImageKeys);
    }
    [TestMethod]
    public async Task DeleteSavedPrimaryPhotoIsDeferredAndCancelPreservesSavedGallery()
    {
        var stores=new Stores();var vm=new ShopWorkspaceViewModel(stores,new Dialogs(),new MockNavigationService());
        vm.ApplyQueryAttributes(new Dictionary<string,object>{{"manage",true},{"shopId",12}});
        await vm.InitializeAsync();await vm.AddCommand.ExecuteAsync(null);vm.ProductName="删除图片";
        vm.AppendEditorPhotos([PngPhoto(),PngPhoto(),PngPhoto()]);await vm.SaveCommand.ExecuteAsync(null);
        stores.Saved!.Id=3;await vm.EditCommand.ExecuteAsync(stores.Saved);
        await vm.DeleteEditorPhotoCommand.ExecuteAsync(vm.EditorImages.Single(x=>x.IsPrimary));
        Assert.HasCount(2,vm.EditorImages);Assert.AreEqual(1,vm.EditorImages.Count(x=>x.IsPrimary));Assert.HasCount(3,stores.GalleryRows);
        vm.CancelEditCommand.Execute(null);await vm.EditCommand.ExecuteAsync(stores.Saved);Assert.HasCount(3,vm.EditorImages);
        var removed=vm.EditorImages.Single(x=>x.IsPrimary).ImageKey;
        vm.ReplaceEditorPhoto(vm.EditorImages.Single(x=>x.IsPrimary),PngPhoto());
        await vm.DeleteEditorPhotoCommand.ExecuteAsync(vm.EditorImages.Single(x=>x.IsPrimary));
        await vm.SaveCommand.ExecuteAsync(null);
        Assert.HasCount(2,stores.GalleryRows);CollectionAssert.AreEqual(new[]{removed},stores.Selection!.RemovedImageKeys);
        Assert.AreEqual(0,stores.Deletes);Assert.AreEqual(1,stores.Creates);
    }
    [TestMethod]
    public async Task DeleteAllSavedPhotosAndRetryCommitPreservesProduct()
    {
        var stores=new Stores();var vm=new ShopWorkspaceViewModel(stores,new Dialogs(),new MockNavigationService());
        vm.ApplyQueryAttributes(new Dictionary<string,object>{{"manage",true},{"shopId",12}});
        await vm.InitializeAsync();await vm.AddCommand.ExecuteAsync(null);vm.ProductName="无图商品";
        vm.AppendEditorPhotos([PngPhoto(),PngPhoto()]);await vm.SaveCommand.ExecuteAsync(null);
        stores.Saved!.Id=3;await vm.EditCommand.ExecuteAsync(stores.Saved);
        foreach(var image in vm.EditorImages.ToArray())await vm.DeleteEditorPhotoCommand.ExecuteAsync(image);
        Assert.IsFalse(vm.HasEditorPhoto);stores.FailGalleryCommit=true;await vm.SaveCommand.ExecuteAsync(null);
        Assert.IsTrue(vm.IsEditing);Assert.HasCount(2,stores.GalleryRows);
        stores.FailGalleryCommit=false;await vm.SaveCommand.ExecuteAsync(null);
        Assert.IsEmpty(stores.GalleryRows);Assert.AreEqual(Guid.Empty,stores.Selection!.PrimaryKey);
        Assert.HasCount(2,stores.Selection.RemovedImageKeys);Assert.AreEqual(0,stores.Deletes);Assert.AreEqual(2,stores.Uploads);
    }
    [TestMethod]
    public async Task DeleteUnsavedPhotoHonorsConfirmationAndNeverUploadsRemovedImage()
    {
        var stores=new Stores();var dialogs=new Dialogs{Confirm=false};var vm=new ShopWorkspaceViewModel(stores,dialogs,new MockNavigationService());
        vm.ApplyQueryAttributes(new Dictionary<string,object>{{"manage",true},{"shopId",12}});
        await vm.InitializeAsync();await vm.AddCommand.ExecuteAsync(null);vm.ProductName="新商品";
        vm.AppendEditorPhotos([PngPhoto(),PngPhoto()]);var image=vm.EditorImages.First();
        await vm.DeleteEditorPhotoCommand.ExecuteAsync(image);Assert.HasCount(2,vm.EditorImages);
        dialogs.Confirm=true;await vm.DeleteEditorPhotoCommand.ExecuteAsync(image);await vm.SaveCommand.ExecuteAsync(null);
        Assert.AreEqual(1,stores.Uploads);Assert.HasCount(1,stores.Selection!.ImageKeys);Assert.IsEmpty(stores.Selection.RemovedImageKeys);
    }
    [TestMethod]
    public async Task MultiplePhotosSaveChosenMainAndReloadWithoutReuploadingExistingImages()
    {
        var stores=new Stores();var vm=new ShopWorkspaceViewModel(stores,new Dialogs(),new MockNavigationService());
        vm.ApplyQueryAttributes(new Dictionary<string,object>{{"manage",true},{"shopId",12}});
        await vm.InitializeAsync();await vm.AddCommand.ExecuteAsync(null);vm.ProductName="多图商品";
        vm.AppendEditorPhotos([PngPhoto(),PngPhoto(),PngPhoto()]);var primary=vm.EditorImages[1].ImageKey;
        vm.SetPrimaryPhotoCommand.Execute(vm.EditorImages[1]);Assert.AreEqual(1,vm.EditorImages.Count(x=>x.IsPrimary));
        Assert.AreEqual(0,stores.Uploads);await vm.SaveCommand.ExecuteAsync(null);
        Assert.AreEqual(3,stores.Uploads);Assert.AreEqual(primary,stores.Selection!.PrimaryKey);Assert.AreEqual(1,stores.Creates);
        stores.Saved!.Id=3;await vm.EditCommand.ExecuteAsync(stores.Saved);
        Assert.HasCount(3,vm.EditorImages);Assert.AreEqual(primary,vm.EditorImages.Single(x=>x.IsPrimary).ImageKey);
        var next=vm.EditorImages.Last();vm.SetPrimaryPhotoCommand.Execute(next);await vm.SaveCommand.ExecuteAsync(null);
        Assert.AreEqual(next.ImageKey,stores.Selection.PrimaryKey);Assert.AreEqual(3,stores.Uploads);
    }
    [TestMethod]
    public async Task PartialGalleryUploadAndPrimaryCommitCanRetryWithoutDuplicateImages()
    {
        var stores=new Stores{FailOnUploadNumber=2};var vm=new ShopWorkspaceViewModel(stores,new Dialogs(),new MockNavigationService());
        vm.ApplyQueryAttributes(new Dictionary<string,object>{{"manage",true},{"shopId",12}});
        await vm.InitializeAsync();await vm.AddCommand.ExecuteAsync(null);vm.ProductName="重试商品";
        vm.AppendEditorPhotos([PngPhoto(),PngPhoto(),PngPhoto()]);await vm.SaveCommand.ExecuteAsync(null);
        Assert.IsTrue(vm.IsEditing);Assert.AreEqual(1,vm.EditorImages.Count(x=>x.Uploaded));
        stores.FailOnUploadNumber=0;stores.FailGalleryCommit=true;await vm.SaveCommand.ExecuteAsync(null);
        Assert.IsTrue(vm.IsEditing);Assert.AreEqual(4,stores.Uploads);
        stores.FailGalleryCommit=false;await vm.SaveCommand.ExecuteAsync(null);
        Assert.AreEqual(4,stores.Uploads);Assert.AreEqual(1,stores.Creates);
        Assert.AreEqual(3,stores.GalleryRows.Select(x=>x.ImageKey).Distinct().Count());
    }
    [TestMethod]
    public async Task GalleryBatchValidationPreservesDraftAndReplacementKeepsImageIdentity()
    {
        var vm=new ShopWorkspaceViewModel(new Stores(),new Dialogs(),new MockNavigationService());
        vm.ApplyQueryAttributes(new Dictionary<string,object>{{"manage",true},{"shopId",12}});
        await vm.InitializeAsync();await vm.AddCommand.ExecuteAsync(null);vm.AppendEditorPhotos([PngPhoto()]);
        var image=vm.EditorImages.Single();var key=image.ImageKey;
        Assert.ThrowsExactly<InvalidOperationException>(()=>vm.AppendEditorPhotos([PngPhoto(),[1,2]]));Assert.HasCount(1,vm.EditorImages);
        Assert.ThrowsExactly<InvalidOperationException>(()=>vm.AppendEditorPhotos(Enumerable.Range(0,20).Select(_=>PngPhoto()).ToList()));
        vm.ReplaceEditorPhoto(image,[0xff,0xd8,0xff,1]);Assert.AreEqual(key,vm.EditorImages.Single().ImageKey);
        Assert.IsTrue(vm.EditorImages.Single().IsPrimary);vm.CancelEditCommand.Execute(null);Assert.IsEmpty(vm.EditorImages);
    }
    [TestMethod]
    public async Task NewProductPhotoIsPreviewedAndUploadedOnlyWhenSaving()
    {
        var stores=new Stores();var vm=new ShopWorkspaceViewModel(stores,new Dialogs(),new MockNavigationService());
        vm.ApplyQueryAttributes(new Dictionary<string,object>{{"manage",true},{"shopId",12}});
        await vm.InitializeAsync();await vm.AddCommand.ExecuteAsync(null);vm.ProductName="新商品";
        var bytes=PngPhoto();var expected=bytes.ToArray();vm.SelectEditorPhoto(bytes);bytes[^1]=9;
        Assert.IsTrue(vm.HasEditorPhoto);Assert.AreEqual("更换商品图片",vm.EditorPhotoAction);
        Assert.AreEqual(0,stores.Saves);Assert.AreEqual(0,stores.Uploads);
        await vm.SaveCommand.ExecuteAsync(null);
        CollectionAssert.AreEqual(expected,stores.UploadedBytes!);Assert.AreEqual(3,stores.ImageProductId);
        Assert.AreEqual(1,stores.Creates);Assert.AreEqual(0,stores.Downloads);Assert.IsFalse(vm.IsEditing);
    }
    [TestMethod]
    public async Task EditingKeepsOriginalPhotoUntilReplacementAndCancelDiscardsNewChoice()
    {
        var stores=new Stores();var vm=new ShopWorkspaceViewModel(stores,new Dialogs(),new MockNavigationService());
        vm.ApplyQueryAttributes(new Dictionary<string,object>{{"manage",true},{"shopId",12}});await vm.InitializeAsync();
        var product=new ShopProduct{Id=3,Name="原商品",Picture=PngPhoto()};
        await vm.EditCommand.ExecuteAsync(product);Assert.IsTrue(vm.HasEditorPhoto);
        await vm.SaveCommand.ExecuteAsync(null);Assert.AreEqual(0,stores.Uploads);
        await vm.EditCommand.ExecuteAsync(product);vm.SelectEditorPhoto([0xff,0xd8,0xff,1]);
        await vm.SaveCommand.ExecuteAsync(null);
        CollectionAssert.AreEqual(new byte[]{0xff,0xd8,0xff,1},stores.UploadedBytes!);
        Assert.AreEqual(3,stores.ImageProductId);Assert.AreEqual(0,stores.Creates);
        await vm.EditCommand.ExecuteAsync(product);vm.SelectEditorPhoto(PngPhoto());vm.CancelEditCommand.Execute(null);
        Assert.IsFalse(vm.HasEditorPhoto);Assert.AreEqual(1,stores.Uploads);
        await vm.AddCommand.ExecuteAsync(null);Assert.IsFalse(vm.HasEditorPhoto);
    }
    [TestMethod]
    public async Task LocalPhotoReplacesTemplateAndFailedUploadRetriesSameProduct()
    {
        var stores=new Stores{FailUpload=true};var catalog=new Templates();
        var vm=new ShopWorkspaceViewModel(stores,new Dialogs(),new MockNavigationService(),environment:new TemplateEnvironment(catalog));
        vm.ApplyQueryAttributes(new Dictionary<string,object>{{"manage",true},{"shopId",12}});
        await vm.InitializeAsync();await vm.AddCommand.ExecuteAsync(null);await vm.OpenPlatformTemplatesCommand.ExecuteAsync(null);
        vm.CopyPlatformTemplateCommand.Execute(catalog.Item);vm.SelectEditorPhoto(PngPhoto());
        var preview=vm.EditorPhoto;
        Assert.ThrowsExactly<InvalidOperationException>(()=>vm.SelectEditorPhoto([1,2,3]));
        Assert.ThrowsExactly<InvalidOperationException>(()=>vm.SelectEditorPhoto(new byte[10*1024*1024+1]));
        Assert.AreSame(preview,vm.EditorPhoto);
        await vm.SaveCommand.ExecuteAsync(null);Assert.IsTrue(vm.IsEditing);Assert.AreEqual(0,stores.Downloads);
        stores.FailUpload=false;await vm.SaveCommand.ExecuteAsync(null);
        Assert.AreEqual(1,stores.Creates);Assert.AreEqual(2,stores.Uploads);Assert.AreEqual(3,stores.Saved!.Id);
        Assert.IsFalse(vm.HasEditorPhoto);
    }
    [TestMethod]
    public async Task ProductEditorLoadsAllShopChoicesAndSavesSingleAndMultipleSelections()
    {
        var stores=new Stores();
        stores.Metadata["categories"]=Enumerable.Range(0,101).Select(i=>new ShopMetadataFacet($"分类{i:000}",0,i+1)).ToList();
        stores.Metadata["brands"]=[new("品牌一",0,1),new("品牌二",0,2)];
        stores.Metadata["tags"]=[new("新品",0,1),new("精选",0,2)];
        var vm=new ShopWorkspaceViewModel(stores,new Dialogs(),new MockNavigationService());
        vm.ApplyQueryAttributes(new Dictionary<string,object>{{"manage",true},{"shopId",12}});
        await vm.InitializeAsync();await vm.AddCommand.ExecuteAsync(null);
        Assert.HasCount(101,vm.CategoryOptions);Assert.AreEqual(12,stores.MetadataShop);
        vm.ProductName="商品";vm.ProductCategoryName="分类100";vm.ProductBrandName="品牌二";
        foreach(var tag in vm.TagOptions)tag.IsSelected=true;
        await vm.SaveCommand.ExecuteAsync(null);
        Assert.AreEqual("分类100",stores.Saved!.CatalogTypeName);Assert.AreEqual("品牌二",stores.Saved.CatalogBrandName);
        CollectionAssert.AreEquivalent(new[]{"新品","精选"},stores.Saved.Tags);
        stores.Saved.Id=3;await vm.EditCommand.ExecuteAsync(stores.Saved);
        Assert.AreEqual("分类100",vm.ProductCategoryName);Assert.AreEqual("品牌二",vm.ProductBrandName);
        Assert.IsTrue(vm.TagOptions.All(x=>x.IsSelected));
        vm.TagOptions.Single(x=>x.Name=="新品").IsSelected=false;
        vm.ClearCategoryCommand.Execute(null);vm.ClearBrandCommand.Execute(null);
        await vm.SaveCommand.ExecuteAsync(null);
        Assert.AreEqual("",stores.Saved.CatalogTypeName);Assert.AreEqual("",stores.Saved.CatalogBrandName);
        CollectionAssert.AreEqual(new[]{"精选"},stores.Saved.Tags);
    }
    [TestMethod]
    public async Task ChoiceReloadPreservesTemplateMetadataAndDraftOnFailure()
    {
        var stores=new Stores();var catalog=new Templates();
        catalog.Item.CatalogTypeId=7;catalog.Item.CatalogType=new(){Id=7,Type="模板分类"};
        catalog.Item.CatalogBrandId=9;catalog.Item.CatalogBrand=new(){Id=9,Brand="模板品牌"};catalog.Item.Tags=["模板标签"];
        var vm=new ShopWorkspaceViewModel(stores,new Dialogs(),new MockNavigationService(),environment:new TemplateEnvironment(catalog));
        vm.ApplyQueryAttributes(new Dictionary<string,object>{{"manage",true},{"shopId",12}});
        await vm.InitializeAsync();await vm.AddCommand.ExecuteAsync(null);await vm.OpenPlatformTemplatesCommand.ExecuteAsync(null);
        vm.CopyPlatformTemplateCommand.Execute(catalog.Item);await vm.LoadMetadataOptionsCommand.ExecuteAsync(null);
        Assert.Contains("模板分类",vm.CategoryOptions);Assert.Contains("模板品牌",vm.BrandOptions);
        Assert.IsTrue(vm.TagOptions.Single(x=>x.Name=="模板标签").IsSelected);
        stores.FailMetadata=true;await vm.LoadMetadataOptionsCommand.ExecuteAsync(null);
        Assert.AreEqual("模板分类",vm.ProductCategoryName);CollectionAssert.AreEqual(new[]{"模板标签"},vm.ProductTags);
        Assert.Contains("加载失败",vm.MetadataMessage);Assert.IsTrue(vm.IsEditing);
        stores.FailMetadata=false;await vm.SaveCommand.ExecuteAsync(null);
        Assert.AreEqual(7,stores.Saved!.CatalogTypeId);Assert.AreEqual(9,stores.Saved.CatalogBrandId);
    }
    [TestMethod]
    public async Task TemplateImageIsUploadedToNewShopProductAndNeverUsesTemplateIdAsTarget()
    {
        var stores=new Stores{TemplatePhoto=[1,2,3]};var catalog=new Templates();
        var vm=new ShopWorkspaceViewModel(stores,new Dialogs(),new MockNavigationService(),environment:new TemplateEnvironment(catalog));
        vm.ApplyQueryAttributes(new Dictionary<string,object>{{"manage",true},{"shopId",12}});
        await vm.InitializeAsync();vm.AddCommand.Execute(null);await vm.OpenPlatformTemplatesCommand.ExecuteAsync(null);
        vm.CopyPlatformTemplateCommand.Execute(catalog.Item);
        Assert.AreEqual(0,stores.Saves);Assert.AreEqual(0,stores.Uploads);
        await vm.SaveCommand.ExecuteAsync(null);
        Assert.AreEqual(88,stores.DownloadId);Assert.AreEqual(12,stores.ImageShopId);
        Assert.AreEqual(3,stores.ImageProductId);Assert.AreEqual(1,stores.Creates);
        CollectionAssert.AreEqual(stores.TemplatePhoto,stores.UploadedBytes!);
        Assert.IsFalse(vm.IsEditing);Assert.IsFalse(vm.HasCopiedTemplatePicture);
    }
    [TestMethod]
    public async Task ImageDownloadFailurePreservesDraftAndDoesNotCreateProduct()
    {
        var stores=new Stores{FailDownload=true};var catalog=new Templates();
        var vm=new ShopWorkspaceViewModel(stores,new Dialogs(),new MockNavigationService(),environment:new TemplateEnvironment(catalog));
        vm.ApplyQueryAttributes(new Dictionary<string,object>{{"manage",true},{"shopId",12}});
        await vm.InitializeAsync();vm.AddCommand.Execute(null);await vm.OpenPlatformTemplatesCommand.ExecuteAsync(null);
        vm.CopyPlatformTemplateCommand.Execute(catalog.Item);await vm.SaveCommand.ExecuteAsync(null);
        Assert.AreEqual(0,stores.Saves);Assert.IsTrue(vm.IsEditing);Assert.AreEqual("平台模板",vm.ProductName);
        stores.FailDownload=false;stores.TemplatePhoto=[4,5];await vm.SaveCommand.ExecuteAsync(null);
        Assert.AreEqual(1,stores.Creates);Assert.AreEqual(1,stores.Uploads);
    }
    [TestMethod]
    public async Task ImageUploadRetryUpdatesCreatedProductWithoutDuplicatesAndCancelClearsPendingPhoto()
    {
        var stores=new Stores{TemplatePhoto=[1,2],FailUpload=true};var catalog=new Templates();
        var vm=new ShopWorkspaceViewModel(stores,new Dialogs(),new MockNavigationService(),environment:new TemplateEnvironment(catalog));
        vm.ApplyQueryAttributes(new Dictionary<string,object>{{"manage",true},{"shopId",12}});
        await vm.InitializeAsync();vm.AddCommand.Execute(null);await vm.OpenPlatformTemplatesCommand.ExecuteAsync(null);
        vm.CopyPlatformTemplateCommand.Execute(catalog.Item);await vm.SaveCommand.ExecuteAsync(null);
        Assert.IsTrue(vm.IsEditing);Assert.Contains("不会重复创建",vm.Message);
        stores.FailUpload=false;await vm.SaveCommand.ExecuteAsync(null);
        Assert.AreEqual(1,stores.Creates);Assert.AreEqual(2,stores.Saves);Assert.AreEqual(3,stores.Saved!.Id);
        Assert.AreEqual(1,stores.Downloads);Assert.AreEqual(2,stores.Uploads);
        vm.AddCommand.Execute(null);await vm.OpenPlatformTemplatesCommand.ExecuteAsync(null);
        vm.CopyPlatformTemplateCommand.Execute(catalog.Item);vm.CancelEditCommand.Execute(null);
        vm.AddCommand.Execute(null);vm.ProductName="手动新增";await vm.SaveCommand.ExecuteAsync(null);
        Assert.AreEqual(1,stores.Downloads);Assert.AreEqual(2,stores.Uploads);
    }
    [TestMethod]
    public async Task PlatformTemplateCopiesIntoUnsavedNewShopProductWithoutTemplateIdentityOrStock()
    {
        var stores=new Stores();var catalog=new Templates();
        var vm=new ShopWorkspaceViewModel(stores,new Dialogs(),new MockNavigationService(),environment:new TemplateEnvironment(catalog));
        vm.ApplyQueryAttributes(new Dictionary<string,object>{{"manage",true},{"shopId",12}});
        await vm.InitializeAsync();vm.AddCommand.Execute(null);
        await vm.OpenPlatformTemplatesCommand.ExecuteAsync(null);
        Assert.IsTrue(vm.IsTemplatePickerVisible);Assert.HasCount(1,vm.PlatformTemplates);
        vm.CopyPlatformTemplateCommand.Execute(vm.PlatformTemplates.Single());
        Assert.AreEqual("平台模板",vm.ProductName);Assert.AreEqual("模板说明",vm.Description);
        Assert.AreEqual(12.5m,decimal.Parse(vm.Price));
        Assert.IsFalse(vm.Published);Assert.IsFalse(vm.IsTemplatePickerVisible);
        Assert.AreEqual(0,stores.Saves);Assert.IsTrue(vm.IsEditing);
        Assert.AreEqual(88,catalog.Item.Id);Assert.AreEqual(900,catalog.Item.AvailableStock);
        await vm.SaveCommand.ExecuteAsync(null);
        Assert.AreEqual(1,stores.Saves);Assert.AreEqual(12,stores.LastShop);
        Assert.AreEqual(0,stores.Saved!.Id);Assert.AreEqual(0,stores.Saved.AvailableStock);
    }
    [TestMethod]
    public async Task TemplateCategoryBrandAndTagsAreCopiedSavedAndPreservedOnEdit()
    {
        var stores=new Stores();var catalog=new Templates();
        catalog.Item.CatalogTypeId=7;catalog.Item.CatalogType=new(){Id=7,Type="模板分类"};
        catalog.Item.CatalogBrandId=9;catalog.Item.CatalogBrand=new(){Id=9,Brand="模板品牌"};
        catalog.Item.Tags=["新品","精选"];
        var vm=new ShopWorkspaceViewModel(stores,new Dialogs(),new MockNavigationService(),environment:new TemplateEnvironment(catalog));
        vm.ApplyQueryAttributes(new Dictionary<string,object>{{"manage",true},{"shopId",12}});
        await vm.InitializeAsync();vm.AddCommand.Execute(null);await vm.OpenPlatformTemplatesCommand.ExecuteAsync(null);
        vm.CopyPlatformTemplateCommand.Execute(catalog.Item);
        Assert.AreEqual("模板分类",vm.ProductCategoryName);Assert.AreEqual("模板品牌",vm.ProductBrandName);
        CollectionAssert.AreEqual(catalog.Item.Tags,vm.ProductTags);Assert.AreNotSame(catalog.Item.Tags,vm.ProductTags);
        await vm.SaveCommand.ExecuteAsync(null);
        Assert.AreEqual(7,stores.Saved!.CatalogTypeId);Assert.AreEqual(9,stores.Saved.CatalogBrandId);
        Assert.AreEqual("模板分类",stores.Saved.CatalogTypeName);CollectionAssert.AreEqual(catalog.Item.Tags,stores.Saved.Tags);
        stores.Saved.Id=3;vm.EditCommand.Execute(stores.Saved);vm.Price="99";
        await vm.SaveCommand.ExecuteAsync(null);
        Assert.AreEqual("模板品牌",stores.Saved.CatalogBrandName);CollectionAssert.AreEqual(catalog.Item.Tags,stores.Saved.Tags);
        vm.AddCommand.Execute(null);Assert.AreEqual("",vm.ProductCategoryName);Assert.IsEmpty(vm.ProductTags);
        Assert.AreEqual("模板分类",catalog.Item.CatalogType.Type);
    }
    [TestMethod]
    public async Task TemplateSelectionSupportsSearchPagingAndLeavesDraftIntactOnFailureOrCancellation()
    {
        var catalog=new Templates();var vm=new ShopWorkspaceViewModel(new Stores(),new Dialogs(),new MockNavigationService(),environment:new TemplateEnvironment(catalog));
        vm.ApplyQueryAttributes(new Dictionary<string,object>{{"manage",true},{"shopId",12}});
        await vm.InitializeAsync();vm.AddCommand.Execute(null);vm.ProductName="草稿";
        await vm.OpenPlatformTemplatesCommand.ExecuteAsync(null);
        Assert.IsTrue(vm.CanNextTemplatePage);await vm.NextPlatformTemplatesCommand.ExecuteAsync(null);
        Assert.AreEqual(1,catalog.Page);Assert.IsTrue(vm.CanPreviousTemplatePage);
        vm.TemplateSearchText="模板";await vm.SearchPlatformTemplatesCommand.ExecuteAsync(null);
        Assert.AreEqual(0,catalog.Page);Assert.AreEqual("模板",catalog.Search);
        catalog.Fail=true;await vm.SearchPlatformTemplatesCommand.ExecuteAsync(null);
        Assert.Contains("加载失败",vm.TemplateMessage);Assert.AreEqual("草稿",vm.ProductName);
        Assert.IsEmpty(vm.PlatformTemplates);
        catalog.Fail=false;catalog.Pending=new(TaskCreationOptions.RunContinuationsAsynchronously);
        var load=vm.SearchPlatformTemplatesCommand.ExecuteAsync(null);
        vm.CancelEditCommand.Execute(null);
        catalog.Pending.SetResult(catalog.Result());await load;
        Assert.IsFalse(vm.IsTemplatePickerVisible);Assert.IsEmpty(vm.PlatformTemplates);
        Assert.AreEqual("草稿",vm.ProductName);
    }
    [TestMethod]
    public async Task TemplatesCannotReplaceExistingProductOrBeCopiedInCustomerMode()
    {
        var catalog=new Templates();var vm=new ShopWorkspaceViewModel(new Stores(),new Dialogs(),new MockNavigationService(),environment:new TemplateEnvironment(catalog));
        vm.ApplyQueryAttributes(new Dictionary<string,object>{{"manage",true},{"shopId",12}});
        await vm.InitializeAsync();vm.EditCommand.Execute(new ShopProduct{Id=3,Name="原商品"});
        await vm.OpenPlatformTemplatesCommand.ExecuteAsync(null);
        vm.CopyPlatformTemplateCommand.Execute(catalog.Item);
        Assert.IsFalse(vm.CanCopyPlatformTemplate);Assert.AreEqual(0,catalog.Calls);
        Assert.AreEqual("原商品",vm.ProductName);
        vm.ApplyQueryAttributes(new Dictionary<string,object>{{"manage",false},{"shopId",12}});
        await vm.InitializeAsync();vm.AddCommand.Execute(null);
        await vm.OpenPlatformTemplatesCommand.ExecuteAsync(null);
        Assert.AreEqual(0,catalog.Calls);Assert.IsFalse(vm.CanCopyPlatformTemplate);
    }
    private sealed class TemplateEnvironment(ICatalogService catalog):IAppEnvironmentService
    {
        public ICatalogService CatalogService=>catalog;
        public IBasketService BasketService=>null!;
        public IOrderService OrderService=>null!;
        public IIdentityService IdentityService=>null!;
        public void UpdateDependencies(bool useMockServices){}
    }
    private sealed class Templates:CatalogMockService,ICatalogService
    {
        Task<IEnumerable<eShop.ClientApp.Models.Catalog.CatalogType>> ICatalogService.GetCatalogTypeAsync()=>Task.FromResult<IEnumerable<eShop.ClientApp.Models.Catalog.CatalogType>>([
            new(){Id=1000,Type="电脑"},new(){Id=1001,Type="CPU",ParentId=1000}
        ]);
        public CatalogItem Item {get;}=new(){Id=88,IsPlatformTemplate=true,Name="平台模板",Description="模板说明",Price=12.5m,AvailableStock=900};
        public int Calls,Page;public string? Search;public bool Fail;
        public TaskCompletionSource<CatalogRoot>? Pending;
        public CatalogRoot Result()=>new(){PageIndex=Page,PageSize=10,Count=21,Data=[Item]};
        Task<CatalogRoot> ICatalogService.GetCatalogPageAsync(string? search,string? searchField,int? brandId,int? typeId,int pageIndex,int pageSize,bool includeUnpublished)
        {
            Calls++;Page=pageIndex;Search=search;
            if(Fail)throw new HttpRequestException("offline");
            return Pending?.Task??Task.FromResult(Result());
        }
    }
    [TestMethod]
    public async Task OwnerUsesRequestedShopAndValidatesEditsBeforeSaving()
    {
        var service=new Stores();var vm=new ShopWorkspaceViewModel(service,new Dialogs(),new MockNavigationService());
        vm.ApplyQueryAttributes(new Dictionary<string,object>{{"manage",true},{"shopId",12}});
        await vm.InitializeAsync();Assert.IsTrue(vm.CanManage);Assert.AreEqual(12,service.LastShop);Assert.IsTrue(service.Management);
        vm.AddCommand.Execute(null);vm.ProductName="商品";vm.Price="-1";
        await vm.SaveCommand.ExecuteAsync(null);Assert.AreEqual(0,service.Saves);Assert.IsTrue(vm.IsEditing);
        vm.Price="12.5";vm.Published=false;await vm.SaveCommand.ExecuteAsync(null);
        Assert.AreEqual(1,service.Saves);Assert.IsFalse(service.Saved!.Published);Assert.AreEqual(12,service.LastShop);
        await vm.DeleteCommand.ExecuteAsync(new ShopProduct{Id=3});Assert.AreEqual(1,service.Deletes);
    }
    [TestMethod]
    public async Task CustomerBrowseNeverRequestsUnpublishedOrWritesEvenIfOwnerFlagPresent()
    {
        var service=new Stores();var vm=new ShopWorkspaceViewModel(service,new Dialogs(),new MockNavigationService());
        vm.ApplyQueryAttributes(new Dictionary<string,object>{{"manage",false},{"shopId",12}});
        await vm.InitializeAsync();Assert.IsFalse(vm.CanManage);Assert.IsFalse(service.Management);
        vm.AddCommand.Execute(null);Assert.IsFalse(vm.IsEditing);
        await vm.SaveCommand.ExecuteAsync(null);await vm.DeleteCommand.ExecuteAsync(new ShopProduct{Id=3});
        Assert.AreEqual(0,service.Saves);Assert.AreEqual(0,service.Deletes);
    }
    [TestMethod]
    public async Task UnavailableRequestedStoreDoesNotFallBackToAnotherShop()
    {
        var service=new Stores();var vm=new ShopWorkspaceViewModel(service,new Dialogs(),new MockNavigationService());
        vm.ApplyQueryAttributes(new Dictionary<string,object>{{"manage",true},{"shopId",99}});
        await vm.InitializeAsync();Assert.IsNull(vm.CurrentShop);Assert.AreEqual(0,service.LastShop);Assert.Contains("不可访问",vm.Message);
    }
    [TestMethod]
    public async Task ProductSupplierAndBarcodeAreSavedRestoredAndValidated()
    {
        var stores=new Stores();var suppliers=new SupplierChoices();
        var vm=new ShopWorkspaceViewModel(stores,new Dialogs(),new MockNavigationService(),supplierService:suppliers);
        vm.ApplyQueryAttributes(new Dictionary<string,object>{{"manage",true},{"shopId",12}});await vm.InitializeAsync();
        await vm.AddCommand.ExecuteAsync(null);Assert.AreEqual(12,suppliers.LastShop);Assert.HasCount(3,vm.SupplierOptions);
        vm.ProductName="条码商品";vm.Barcode=" 0012345678905 ";vm.SelectedSupplier=vm.SupplierOptions.Single(x=>x.Id==7);
        await vm.SaveCommand.ExecuteAsync(null);Assert.AreEqual("0012345678905",stores.Saved!.Barcode);Assert.AreEqual(7L,stores.Saved.SupplierId);
        stores.Saved.Id=3;await vm.EditCommand.ExecuteAsync(stores.Saved);Assert.AreEqual("0012345678905",vm.Barcode);Assert.AreEqual(7L,vm.SelectedSupplier.Id);
        vm.SelectedSupplier=vm.SupplierOptions.Single(x=>x.Id==8);vm.Barcode="00001";await vm.LoadMetadataOptionsCommand.ExecuteAsync(null);
        Assert.AreEqual(8L,vm.SelectedSupplier.Id);Assert.AreEqual("00001",vm.Barcode);
        suppliers.Fail=true;await vm.LoadMetadataOptionsCommand.ExecuteAsync(null);await vm.SaveCommand.ExecuteAsync(null);Assert.AreEqual(1,stores.Saves);Assert.IsTrue(vm.IsEditing);
        suppliers.Fail=false;await vm.LoadMetadataOptionsCommand.ExecuteAsync(null);vm.Barcode=new string('1',51);await vm.SaveCommand.ExecuteAsync(null);Assert.AreEqual(1,stores.Saves);
        vm.Barcode="";vm.SelectedSupplier=vm.SupplierOptions[0];await vm.SaveCommand.ExecuteAsync(null);Assert.AreEqual(0L,stores.Saved.SupplierId);Assert.AreEqual("",stores.Saved.Barcode);
        await vm.AddCommand.ExecuteAsync(null);Assert.AreEqual("",vm.Barcode);Assert.AreEqual(0L,vm.SelectedSupplier.Id);
    }
    [TestMethod]
    public async Task SupplierFilterUsesCurrentShopPreservesSelectionAndResetsOnShopChange()
    {
        var stores=new Stores();var suppliers=new SupplierChoices();
        var vm=new ShopWorkspaceViewModel(stores,new Dialogs(),new MockNavigationService(),supplierService:suppliers);
        vm.ApplyQueryAttributes(new Dictionary<string,object>{{"manage",true},{"shopId",12}});await vm.InitializeAsync();
        Assert.AreEqual("全部供货商",vm.FilterSupplierOptions[0].Name);Assert.IsNull(stores.FilteredSupplier);
        await vm.SelectSupplierFilterAsync(vm.FilterSupplierOptions.Single(x=>x.Id==7));Assert.AreEqual(7L,stores.FilteredSupplier);Assert.AreEqual(12,stores.LastShop);
        await vm.RefreshCommand.ExecuteAsync(null);Assert.AreEqual(7L,vm.SupplierFilter.Id);Assert.AreEqual(7L,stores.FilteredSupplier);
        suppliers.Fail=true;await vm.RefreshCommand.ExecuteAsync(null);Assert.AreEqual(7L,stores.FilteredSupplier);StringAssert.Contains(vm.Message,"供货商筛选选项加载失败");
        suppliers.Fail=false;await vm.RefreshCommand.ExecuteAsync(null);Assert.AreEqual(7L,vm.SupplierFilter.Id);
        await vm.SelectSupplierFilterAsync(vm.FilterSupplierOptions[0]);Assert.IsNull(stores.FilteredSupplier);
        await vm.SelectSupplierFilterAsync(vm.FilterSupplierOptions.Single(x=>x.Id==8));
        vm.CurrentShop=new ShopDirectoryEntry(99,"另一店","","",true);Assert.AreEqual(0L,vm.SupplierFilter.Id);Assert.HasCount(1,vm.FilterSupplierOptions);
    }
    private sealed class SupplierChoices:IShopSupplierService
    {
        public int LastShop;public bool Fail;
        public Task<List<eShop.Suppliers.SupplierOption>> GetSupplierOptionsAsync(int shopId,CancellationToken ct)
        {LastShop=shopId;if(Fail)throw new HttpRequestException();return Task.FromResult(new List<eShop.Suppliers.SupplierOption>{new(7,"本店供货商甲"),new(8,"本店供货商乙")});}
        public Task<eShop.Suppliers.SupplierPage> GetSuppliersAsync(int shopId,string search,int page,CancellationToken ct)=>throw new NotSupportedException();
        public Task<eShop.Suppliers.ShopSupplier> GetSupplierAsync(int shopId,long id,CancellationToken ct)=>throw new NotSupportedException();
        public Task<eShop.Suppliers.ShopSupplier> SaveSupplierAsync(int shopId,long? id,eShop.Suppliers.SaveSupplier request,CancellationToken ct)=>throw new NotSupportedException();
        public Task<eShop.Suppliers.SupplierDocumentUpdate> UploadSupplierDocumentAsync(int shopId,long id,string kind,long revision,string fileName,byte[] bytes,CancellationToken ct)=>throw new NotSupportedException();
        public Task<SupplierDocumentContent> GetSupplierDocumentAsync(int shopId,long id,string kind,CancellationToken ct)=>throw new NotSupportedException();
    }
    private sealed class Dialogs:IDialogService
    {
        public bool Confirm=true;
        public Queue<bool> Answers=new();public List<(string Message,string Accept,string Cancel)> Prompts=[];
        public Task ShowAlertAsync(string message,string title,string buttonLabel)=>Task.CompletedTask;
        public Task<bool> ShowConfirmationAsync(string message,string title,string accept,string cancel)
        {Prompts.Add((message,accept,cancel));return Task.FromResult(Answers.Count>0?Answers.Dequeue():Confirm);}
    }
    private sealed class Stores:IShopWorkspaceService
    {
        public eShop.StoreCommerce.StoreAttributeDefinition[] AttributeDefinitions { get; init; } = [];
        public Task<eShop.StoreCommerce.StoreAttributeDefinition[]> GetAttributeDefinitionsAsync(int id,CancellationToken ct)
            => Task.FromResult(AttributeDefinitions);
        public long? FilteredSupplier;
        public Task<ShopProductPage> GetStoreProductsAsync(int id,bool management,int page,string search,CancellationToken ct,bool? published,string category,string brand,string tag,int? productId,long? supplierId)
        {FilteredSupplier=supplierId;return GetStoreProductsAsync(id,management,page,search,ct);}
        public List<ProductGalleryImage> GalleryRows=[];public Dictionary<Guid,byte[]> GalleryBytes=[];
        public ProductGallerySelection? Selection;public int FailOnUploadNumber;public bool FailGalleryCommit;
        public TaskCompletionSource<List<ProductGalleryImage>>? PendingPreviewGallery;public TaskCompletionSource<byte[]>? PendingPreviewPhoto;
        public bool FailPreviewPhoto;public int PreviewShop,PreviewProduct;public Guid PreviewKey;
        public Task<List<ProductGalleryImage>> GetProductGalleryAsync(int shopId,int productId,CancellationToken ct)=>PendingPreviewGallery?.Task??Task.FromResult(GalleryRows.ToList());
        public Task<byte[]> GetProductGalleryPhotoAsync(int shopId,int productId,Guid imageKey,CancellationToken ct)
        {PreviewShop=shopId;PreviewProduct=productId;PreviewKey=imageKey;if(FailPreviewPhoto)throw new HttpRequestException();return PendingPreviewPhoto?.Task??Task.FromResult(GalleryBytes[imageKey]);}
        public async Task UploadProductGalleryPhotoAsync(int shopId,int productId,Guid imageKey,byte[] bytes,CancellationToken ct)
        {
            if(FailOnUploadNumber>0&&Uploads+1==FailOnUploadNumber){Uploads++;throw new HttpRequestException("offline");}
            await UploadStoreProductPhotoAsync(shopId,productId,bytes,ct);GalleryBytes[imageKey]=bytes.ToArray();
            if(GalleryRows.All(x=>x.ImageKey!=imageKey))GalleryRows.Add(new(imageKey,false,GalleryRows.Count));
        }
        public Task SaveProductGalleryAsync(int shopId,int productId,ProductGallerySelection selection,CancellationToken ct)
        {
            if(FailGalleryCommit)throw new HttpRequestException("offline");Selection=selection;
            GalleryRows=selection.ImageKeys.Select((key,index)=>new ProductGalleryImage(key,key==selection.PrimaryKey,index)).ToList();return Task.CompletedTask;
        }
        public readonly Dictionary<string,List<ShopMetadataFacet>> Metadata=new();
        public bool FailMetadata;public int MetadataShop;
        public Task<ShopMetadataFacetPage> GetShopMetadataAsync(int shopId,string kind,string search,int pageIndex,int pageSize,CancellationToken ct)
        {
            if(FailMetadata)throw new HttpRequestException("offline");MetadataShop=shopId;
            var rows=Metadata.GetValueOrDefault(kind)??[];
            return Task.FromResult(new ShopMetadataFacetPage(pageIndex,pageSize,rows.Count,rows.Skip(pageIndex*pageSize).Take(pageSize).ToList()));
        }
        public byte[]? TemplatePhoto,UploadedBytes;public bool FailDownload,FailUpload;
        public int Downloads,Uploads,Creates,DownloadId,ImageShopId,ImageProductId;
        public Task<byte[]> GetPlatformTemplatePhotoAsync(int templateId,CancellationToken ct)
        {DownloadId=templateId;Downloads++;if(FailDownload)throw new HttpRequestException("图片下载失败");return Task.FromResult(TemplatePhoto!);}
        public Task UploadStoreProductPhotoAsync(int shopId,int productId,byte[] bytes,CancellationToken ct)
        {ImageShopId=shopId;ImageProductId=productId;UploadedBytes=bytes;Uploads++;if(FailUpload)throw new HttpRequestException("图片上传失败");return Task.CompletedTask;}
        public int LastShop,Saves,Deletes;public bool Management;public ShopProduct? Saved;
        public Task<List<ShopDirectoryEntry>> GetStoreDirectoryAsync(bool owned,CancellationToken ct)=>Task.FromResult(new List<ShopDirectoryEntry>{new(12,"本店","分类","地址",true)});
        public Task<ShopProductPage> GetStoreProductsAsync(int id,bool management,int page,string search,CancellationToken ct)
        {LastShop=id;Management=management;return Task.FromResult(new ShopProductPage(page,20,0,[]));}
        public Task<ShopProduct> SaveStoreProductAsync(int id,ShopProduct product,CancellationToken ct){LastShop=id;Saved=product;Saves++;if(product.Id==0)Creates++;return Task.FromResult(new ShopProduct{Id=product.Id==0?3:product.Id});}
        public Exception? DeleteError,UnpublishError;public int Unpublishes,UnpublishedProduct;
        public Task UnpublishStoreProductAsync(int id,int productId,CancellationToken ct)
        {LastShop=id;Unpublishes++;UnpublishedProduct=productId;if(UnpublishError is not null)throw UnpublishError;return Task.CompletedTask;}
        public Task DeleteStoreProductAsync(int id,int productId,CancellationToken ct){LastShop=id;Deletes++;if(DeleteError is not null)throw DeleteError;return Task.CompletedTask;}
    }
}

