using eShop.Suppliers;
namespace eShop.ClientApp.Views;

public partial class ShopSuppliersView:ContentPageBase,IQueryAttributable
{
    private bool _wrapped,_picking;
    public ShopSuppliersView(ShopSuppliersViewModel vm){BindingContext=vm;InitializeComponent();}
    public void ApplyQueryAttributes(IDictionary<string,object> query)
    {if(BindingContext is ShopSuppliersViewModel vm)vm.ApplyQueryAttributes(query);if(!_wrapped){AdminNavigationHost.WrapChild(this,"shop-suppliers");_wrapped=true;}}
    protected override void OnDisappearing(){(BindingContext as ShopSuppliersViewModel)?.Stop();base.OnDisappearing();}
    private async void OnDetailsClicked(object sender,EventArgs e){if(BindingContext is ShopSuppliersViewModel vm&&sender is Button {BindingContext:SupplierEditorRow row})await vm.ToggleDetailsAsync(row);}
    private async void OnSaveClicked(object sender,EventArgs e){if(BindingContext is ShopSuppliersViewModel vm&&sender is Button {BindingContext:SupplierEditorRow row})await vm.SaveAsync(row);}
    private async void OnDeleteClicked(object sender,EventArgs e){if(BindingContext is ShopSuppliersViewModel vm&&sender is Button {BindingContext:SupplierEditorRow row})await vm.DeleteAsync(row);}
    private void OnCancelClicked(object sender,EventArgs e){if(BindingContext is ShopSuppliersViewModel vm&&sender is Button {BindingContext:SupplierEditorRow row})vm.CancelEdit(row);}
    private async void OnProductClicked(object sender,EventArgs e){if(BindingContext is ShopSuppliersViewModel vm&&sender is Button {BindingContext:SupplierProductRef product})await vm.OpenProductAsync(product);}
    private async void OnProductSearch(object sender,EventArgs e){if(BindingContext is ShopSuppliersViewModel vm&&sender is SearchBar {BindingContext:SupplierEditorRow row})await vm.LoadProductsAsync(row,0);}
    private async void OnSearchProductsClicked(object sender,EventArgs e){if(BindingContext is ShopSuppliersViewModel vm&&sender is Button {BindingContext:SupplierEditorRow row})await vm.LoadProductsAsync(row,0);}
    private async void OnPreviousProductsClicked(object sender,EventArgs e){if(BindingContext is ShopSuppliersViewModel vm&&sender is Button {BindingContext:SupplierEditorRow row}&&row.CanPreviousProducts)await vm.LoadProductsAsync(row,row.ProductPage-1);}
    private async void OnNextProductsClicked(object sender,EventArgs e){if(BindingContext is ShopSuppliersViewModel vm&&sender is Button {BindingContext:SupplierEditorRow row}&&row.CanNextProducts)await vm.LoadProductsAsync(row,row.ProductPage+1);}
    private async void OnUploadDocumentClicked(object sender,EventArgs e)
    {
        if(_picking||BindingContext is not ShopSuppliersViewModel {CanManage:true} vm||sender is not Button {BindingContext:SupplierQualificationEditor qualification})return;
        if(qualification.Owner.Id==0){vm.Message="请先保存供货商，再上传资质材料。";return;}
        _picking=true;
        try
        {
            var types=new FilePickerFileType(new Dictionary<DevicePlatform,IEnumerable<string>>{
                [DevicePlatform.WinUI]=[".pdf",".jpg",".jpeg",".png",".webp"],[DevicePlatform.Android]=["application/pdf","image/jpeg","image/png","image/webp"],
                [DevicePlatform.iOS]=["com.adobe.pdf","public.jpeg","public.png","org.webmproject.webp"],[DevicePlatform.MacCatalyst]=["com.adobe.pdf","public.jpeg","public.png","org.webmproject.webp"]});
            var file=await FilePicker.Default.PickAsync(new PickOptions{PickerTitle="选择资质材料（最多 10 MB）",FileTypes=types});if(file is null)return;
            await using var input=await file.OpenReadAsync();using var output=new MemoryStream();var buffer=new byte[81920];int count;
            while((count=await input.ReadAsync(buffer))>0){if(output.Length+count>10*1024*1024)throw new InvalidOperationException("每份资质材料最多 10 MB。");await output.WriteAsync(buffer.AsMemory(0,count));}
            await vm.UploadAsync(qualification,file.FileName,output.ToArray());
        }
        catch(Exception ex){vm.Message=ex.Message;}
        finally{_picking=false;}
    }
    private async void OnOpenDocumentClicked(object sender,EventArgs e)
    {
        if(BindingContext is not ShopSuppliersViewModel {CanManage:true} vm||sender is not Button {BindingContext:SupplierQualificationEditor {Document:not null} qualification})return;
        try
        {
            var file=await vm.DownloadAsync(qualification);if(file is null)return;
            var extension=file.ContentType switch{"application/pdf"=>".pdf","image/jpeg"=>".jpg","image/png"=>".png","image/webp"=>".webp",_=>throw new InvalidOperationException("不支持的材料格式。")};
            var path=Path.Combine(FileSystem.CacheDirectory,"supplier-"+Guid.NewGuid().ToString("N")+extension);await File.WriteAllBytesAsync(path,file.Data);
            if(!await Launcher.Default.OpenAsync(new OpenFileRequest{Title=qualification.Title,File=new ReadOnlyFile(path,file.ContentType)}))vm.Message="无法打开材料，请确认已安装相应的查看程序。";
        }
        catch(Exception ex){vm.Message=ex.Message;}
    }
}
