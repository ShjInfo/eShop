using eShop.ClientApp.Services.Shops;

namespace eShop.ClientApp.Views;
public partial class ShopWorkspaceView:ContentPageBase, IQueryAttributable
{
    public ShopWorkspaceView(ShopWorkspaceViewModel viewModel){BindingContext=viewModel;InitializeComponent();}

    private async void OnOpenListingTemplatesClicked(object sender,EventArgs e)
    {
        if(BindingContext is not ShopWorkspaceViewModel {CanManage:true,CurrentShop:{ } shop}
            ||Handler?.MauiContext?.Services is not {} services)return;
        await Navigation.PushAsync(new ShopListingTemplatesPage(shop.Id,services.GetRequiredService<ShopRegistrationService>()));
    }
    private bool _navigationAttached;
    private async void OnContactSettingsClicked(object sender, EventArgs e)
    {
        if (BindingContext is ShopWorkspaceViewModel { CanManage: true, CurrentShop: { } shop })
            await ShopContactSettingsPage.OpenAsync(this, shop.Id, review: false);
    }
    private void OnEditorCategoryToggleClicked(object sender,EventArgs e)
    {if(BindingContext is ShopWorkspaceViewModel vm&&sender is Button {BindingContext:ProductCategoryTreeRow row})vm.ToggleEditorCategoryCommand.Execute(row);}
    private void OnEditorCategorySelectClicked(object sender,EventArgs e)
    {if(BindingContext is ShopWorkspaceViewModel vm&&sender is Button {BindingContext:ProductCategoryTreeRow row})vm.SelectEditorCategoryCommand.Execute(row);}
    private void OnEditorCategoryTapped(object sender,TappedEventArgs e)
    {if(BindingContext is ShopWorkspaceViewModel vm&&sender is Element {BindingContext:ProductCategoryTreeRow row})vm.SelectEditorCategoryCommand.Execute(row);}
    private async void OnSupplierFilterChanged(object sender,EventArgs e)
    {
        if(BindingContext is ShopWorkspaceViewModel vm&&sender is Picker {SelectedItem:eShop.Suppliers.SupplierOption choice})
            await vm.SelectSupplierFilterAsync(choice);
    }
    private async void OnMetadataFilterChanged(object sender,EventArgs e)
    {
        if(BindingContext is ShopWorkspaceViewModel vm&&sender is Picker {SelectedItem:ProductFilterChoice choice} picker)
            await vm.SelectMetadataFilterAsync(picker.StyleId,choice);
    }
    private async void OnPublicationFilterChanged(object sender,EventArgs e)
    {
        if(BindingContext is ShopWorkspaceViewModel vm&&sender is Picker picker)
            await vm.SelectPublicationFilterAsync(picker.SelectedIndex);
    }
    public void ApplyQueryAttributes(IDictionary<string, object> query)
    {
        if (_navigationAttached || !query.TryGetValue("manage", out var mode) || !Convert.ToBoolean(mode)) return;
        var section = query.TryGetValue("section", out var value) ? value as string : null;
        if (section != "shop-products") section = "my-shops";
        if (section == "shop-products")
        {
            Title = "商品列表";
            LegacyWorkspace.IsVisible = false;
            ProductListWorkspace.IsVisible = true;
            ((Layout)ProductEditor.Parent).Children.Remove(ProductEditor);
            ProductEditorSlot.Content = ProductEditor;
        }
        AdminNavigationHost.WrapChild(this, section);
        _navigationAttached = true;
    }
    private async void OnProductReviewsClicked(object sender,EventArgs e)
    {
        if(BindingContext is ShopWorkspaceViewModel vm&&sender is Button {BindingContext:Services.Shops.ShopProduct product})
            await vm.OpenProductReviewsAsync(product);
    }
    protected override void OnAppearing(){base.OnAppearing();AttachPreviewKeyboard();}
    protected override void OnHandlerChanged(){base.OnHandlerChanged();AttachPreviewKeyboard();}
    protected override void OnHandlerChanging(HandlerChangingEventArgs args){DetachPreviewKeyboard();base.OnHandlerChanging(args);}
    partial void AttachPreviewKeyboard();
    partial void DetachPreviewKeyboard();
    protected override void OnDisappearing(){DetachPreviewKeyboard();ClearImageDrag();(BindingContext as ShopWorkspaceViewModel)?.Stop();base.OnDisappearing();}
    private const string ImageDragTokenKey="eshop-product-image-drag";
    private ProductEditorImage _draggedImage;
    private string _imageDragToken;
    private long _ignoreImageTapUntil;
    private double _previewPanX,_previewPanY;
    private async void OnListProductImageTapped(object sender,TappedEventArgs e)
    {
        if(BindingContext is ShopWorkspaceViewModel vm&&sender is Element {BindingContext:Services.Shops.ShopProduct product})
            await vm.OpenProductImagePreview(product);
    }
    private void OnProductImageTapped(object sender,TappedEventArgs e)
    {
        if(_draggedImage is not null||Environment.TickCount64<_ignoreImageTapUntil||BindingContext is not ShopWorkspaceViewModel vm)return;
        if(sender is Element {BindingContext:ProductEditorImage image}&&vm.EditorImages.Contains(image))
            vm.OpenImagePreview(image.Source,$"{vm.ProductName} · 第 {image.Position} 张"+(image.IsPrimary?"（主图）":""));
        else if(sender is Element {BindingContext:ShopWorkspaceViewModel})vm.OpenImagePreview(vm.EditorPhoto,$"{vm.ProductName} · 主图");
    }
    private void OnPreviewPanUpdated(object sender,PanUpdatedEventArgs e)
    {
        if(BindingContext is not ShopWorkspaceViewModel {IsImagePreviewVisible:true} vm)return;
        if(e.StatusType==GestureStatus.Started){_previewPanX=vm.PreviewOffsetX;_previewPanY=vm.PreviewOffsetY;}
        if(e.StatusType!=GestureStatus.Running)return;
        var maxX=Math.Max(0,ImagePreviewViewport.Width*(vm.PreviewZoom-1)/2);
        var maxY=Math.Max(0,ImagePreviewViewport.Height*(vm.PreviewZoom-1)/2);
        vm.PreviewOffsetX=Math.Clamp(_previewPanX+e.TotalX,-maxX,maxX);
        vm.PreviewOffsetY=Math.Clamp(_previewPanY+e.TotalY,-maxY,maxY);
    }
    protected override bool OnBackButtonPressed()
    {
        if(BindingContext is ShopWorkspaceViewModel {IsImagePreviewVisible:true} vm){vm.CloseImagePreviewCommand.Execute(null);return true;}
        return base.OnBackButtonPressed();
    }
    private void ClearImageDrag()
    {
        if(BindingContext is ShopWorkspaceViewModel vm)foreach(var image in vm.EditorImages)image.IsDropTarget=false;
        _draggedImage=null;_imageDragToken=null;
    }
    private bool ValidImageDrag(object token,ProductEditorImage target)
        =>token is string value&&value==_imageDragToken&&_draggedImage is not null
            &&BindingContext is ShopWorkspaceViewModel {CanEditImages:true} vm
            &&vm.EditorImages.Contains(_draggedImage)&&vm.EditorImages.Contains(target)&&!ReferenceEquals(target,_draggedImage);
    private void OnImageDragStarting(object sender,DragStartingEventArgs e)
    {
        ClearImageDrag();
        if(BindingContext is not ShopWorkspaceViewModel {CanEditImages:true} vm
            ||sender is not Element {BindingContext:ProductEditorImage image}||!vm.EditorImages.Contains(image)){e.Cancel=true;return;}
        _draggedImage=image;_imageDragToken=Guid.NewGuid().ToString("N");
        e.Data.Properties[ImageDragTokenKey]=_imageDragToken;e.Data.Text="商品图片排序";
    }
    private void OnImageDragOver(object sender,DragEventArgs e)
    {
        var valid=sender is Element {BindingContext:ProductEditorImage target}
            &&e.Data.Properties.TryGetValue(ImageDragTokenKey,out var token)&&ValidImageDrag(token,target);
        e.AcceptedOperation=valid?DataPackageOperation.Copy:DataPackageOperation.None;
        if(BindingContext is ShopWorkspaceViewModel vm)foreach(var image in vm.EditorImages)image.IsDropTarget=valid&&ReferenceEquals(image,(sender as Element)?.BindingContext);
    }
    private void OnImageDragLeave(object sender,DragEventArgs e)
    {
        if(sender is Element {BindingContext:ProductEditorImage image})image.IsDropTarget=false;
    }
    private void OnImageDrop(object sender,DropEventArgs e)
    {
        e.Handled=true;
        try
        {
            if(sender is Element {BindingContext:ProductEditorImage target}
                &&e.Data.Properties.TryGetValue(ImageDragTokenKey,out var token)&&ValidImageDrag(token,target)
                &&BindingContext is ShopWorkspaceViewModel vm)vm.MovePhotoTo(_draggedImage,target);
        }
        finally{_ignoreImageTapUntil=Environment.TickCount64+400;ClearImageDrag();}
    }
    private void OnImageDragCompleted(object sender,DropCompletedEventArgs e){_ignoreImageTapUntil=Environment.TickCount64+400;ClearImageDrag();}
    private async void OnCopyPlatformTemplateClicked(object sender, EventArgs e)
    {
        if (BindingContext is not ShopWorkspaceViewModel vm
            || sender is not Button { BindingContext: Models.Catalog.CatalogItem template }) return;
        if (vm.IsWorking)
        {
            vm.TemplateMessage = "模板正在加载，请稍后再点击复制。";
            return;
        }
        if (!vm.CanCopyPlatformTemplate || !vm.PlatformTemplates.Contains(template))
        {
            await DisplayAlertAsync("复制商品", "请在新增商品时重新选择平台模板。", "确定");
            return;
        }
        vm.CopyPlatformTemplateCommand.Execute(template);
        var scroll = ProductListWorkspace.IsVisible ? ProductEditorScroll : LegacyWorkspace;
        if (scroll.Handler is not null)
            await scroll.ScrollToAsync(ProductNameEntry, ScrollToPosition.Start, false);
    }
    private void OnProductDetailsClicked(object sender,EventArgs e)
    {
        if(BindingContext is ShopWorkspaceViewModel vm&&sender is Button {BindingContext:Services.Shops.ShopProduct product})
            vm.ToggleProductDetails(product);
    }
    private async void OnEditProductClicked(object sender,EventArgs e)
    {
        if(BindingContext is not ShopWorkspaceViewModel vm
            ||sender is not Button {BindingContext:Services.Shops.ShopProduct product}||!vm.CanManage)return;
        if(vm.IsWorking){vm.Message="商品正在加载，请稍后再点击编辑。";return;}
        await vm.EditCommand.ExecuteAsync(product);
        if(!vm.IsEditing)return;
        var scroll=ProductListWorkspace.IsVisible?ProductEditorScroll:LegacyWorkspace;
        if(scroll.Handler is not null)await scroll.ScrollToAsync(ProductNameEntry,ScrollToPosition.Start,false);
    }
    private async void OnTogglePublicationClicked(object sender,EventArgs e)
    {
        if(BindingContext is not ShopWorkspaceViewModel vm
            ||sender is not Button {BindingContext:Services.Shops.ShopProduct product}||!vm.CanManage)return;
        if(vm.IsWorking){vm.Message="商品正在加载，请稍后再切换上架状态。";return;}
        await vm.TogglePublicationCommand.ExecuteAsync(product);
    }
    private async void OnDeleteProductClicked(object sender,EventArgs e)
    {
        if(BindingContext is not ShopWorkspaceViewModel vm
            ||sender is not Button {BindingContext:Services.Shops.ShopProduct product}||!vm.CanManage)return;
        if(vm.IsWorking){vm.Message="商品正在加载，请稍后再点击删除。";return;}
        await vm.DeleteCommand.ExecuteAsync(product);
    }
    private bool _picking;
    private static async Task<byte[]> PickProductPhotoAsync()
    {
        var file=await FilePicker.Default.PickAsync(new PickOptions{PickerTitle="选择商品图片（不超过 10 MB）",FileTypes=FilePickerFileType.Images});
        if(file is null)return null;
        return await ReadProductPhotoAsync(file);
    }
    private static async Task<byte[]> ReadProductPhotoAsync(FileResult file)
    {
        await using var input=await file.OpenReadAsync();using var output=new MemoryStream();var buffer=new byte[81920];int count;
        while((count=await input.ReadAsync(buffer))>0){if(output.Length+count>10*1024*1024)throw new InvalidOperationException("商品图片不能超过 10 MB。");output.Write(buffer,0,count);}
        return output.ToArray();
    }
    private async void OnChooseEditorPhotoClicked(object sender,EventArgs e)
    {
        if(_picking||BindingContext is not ShopWorkspaceViewModel {CanEditImages:true} vm)return;
        _picking=true;
        try
        {
            var files=(await FilePicker.Default.PickMultipleAsync(new PickOptions{PickerTitle="选择商品图片（可多选，每张不超过 10 MB）",FileTypes=FilePickerFileType.Images}))?.ToList();
            if(files is null||files.Count==0)return;
            if(vm.EditorImages.Count+files.Count>20)throw new InvalidOperationException("每件商品最多 20 张图片。");
            var images=new List<byte[]>();foreach(var file in files)images.Add(await ReadProductPhotoAsync(file));
            vm.AppendEditorPhotos(images);
        }
        catch(Exception ex){await DisplayAlertAsync("商品图片",ex.Message,"确定");}
        finally{_picking=false;}
    }
    private void OnSetPrimaryPhotoClicked(object sender,EventArgs e)
    {
        if(BindingContext is ShopWorkspaceViewModel vm&&sender is Button {BindingContext:ProductEditorImage image})vm.SetPrimaryPhotoCommand.Execute(image);
    }
    private void OnMovePhotoPreviousClicked(object sender,EventArgs e)
    {
        if(BindingContext is ShopWorkspaceViewModel vm&&sender is Button {BindingContext:ProductEditorImage image})vm.MovePhotoPreviousCommand.Execute(image);
    }
    private void OnMovePhotoNextClicked(object sender,EventArgs e)
    {
        if(BindingContext is ShopWorkspaceViewModel vm&&sender is Button {BindingContext:ProductEditorImage image})vm.MovePhotoNextCommand.Execute(image);
    }
    private async void OnDeleteEditorPhotoClicked(object sender,EventArgs e)
    {
        if(BindingContext is ShopWorkspaceViewModel vm&&sender is Button {BindingContext:ProductEditorImage image})await vm.DeleteEditorPhotoCommand.ExecuteAsync(image);
    }
    private async void OnReplaceEditorPhotoClicked(object sender,EventArgs e)
    {
        if(_picking||BindingContext is not ShopWorkspaceViewModel {CanEditImages:true} vm||sender is not Button {BindingContext:ProductEditorImage image})return;
        _picking=true;
        try{var bytes=await PickProductPhotoAsync();if(bytes is not null)vm.ReplaceEditorPhoto(image,bytes);}
        catch(Exception ex){await DisplayAlertAsync("商品图片",ex.Message,"确定");}
        finally{_picking=false;}
    }
    private async void OnUploadPhotoClicked(object sender,EventArgs e)
    {
        if(_picking||BindingContext is not ShopWorkspaceViewModel vm||!vm.CanManage||sender is not Button button||button.BindingContext is not Services.Shops.ShopProduct product)return;
        _picking=true;
        try
        {
            var bytes=await PickProductPhotoAsync();
            if(bytes is not null)await vm.UploadPhotoAsync(product,bytes);
        }
        catch(Exception ex){await DisplayAlertAsync("商品图片",ex.Message,"确定");}
        finally{_picking=false;}
    }
}
