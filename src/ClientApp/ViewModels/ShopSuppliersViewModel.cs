using System.Collections.ObjectModel;
using eShop.ClientApp.Services;
using eShop.ClientApp.Services.Shops;
using eShop.ClientApp.Services.Theme;
using eShop.ClientApp.ViewModels.Base;
using eShop.Suppliers;

namespace eShop.ClientApp.ViewModels;

public partial class SupplierQualificationEditor(SupplierEditorRow owner,string kind,string title):ObservableObject
{
    public SupplierEditorRow Owner {get;}=owner;public string Kind {get;}=kind;public string Title {get;}=title;
    [ObservableProperty] private string _notes="";
    [ObservableProperty] private SupplierDocumentInfo _document;
    public bool HasDocument=>Document is not null;
    public string DocumentText=>Document is null?"尚未上传材料（PDF 或图片，每份最多 10 MB）":$"{Document.FileName} · {Document.Length/1024d:0.#} KB";
    public string UploadText=>HasDocument?"更换材料":"上传材料";
    partial void OnDocumentChanged(SupplierDocumentInfo value){OnPropertyChanged(nameof(HasDocument));OnPropertyChanged(nameof(DocumentText));OnPropertyChanged(nameof(UploadText));}
}
public partial class SupplierProductChoice(SupplierEditorRow owner,SupplierProductRef product,bool selected):ObservableObject
{
    public SupplierProductRef Product {get;}=product;
    public string Name=>$"#{Product.Id} · {Product.Name}";
    [ObservableProperty] private bool _isSelected=selected;
    partial void OnIsSelectedChanged(bool value)=>owner.SelectProduct(Product,value);
}
public partial class SupplierEditorRow:ObservableObject
{
    public ShopSupplier Saved {get;private set;}
    public long Id=>Saved.Id;
    public long Revision {get;private set;}
    public List<SupplierProductRef> Products=>Saved.Products;
    public ObservableCollection<SupplierQualificationEditor> Qualifications {get;}=[];
    public ObservableCollection<SupplierProductChoice> ProductOptions {get;}=[];
    private readonly Dictionary<int,SupplierProductRef> _selected=[];
    public string SelectedProductsText=>$"已选择 {_selected.Count} 件商品";
    [ObservableProperty] private string _name="";
    [ObservableProperty] private string _contact="";
    [ObservableProperty] private string _phone="";
    [ObservableProperty] private string _customerReviews="";
    [ObservableProperty] private string _taxId="";
    [ObservableProperty] private string _bankName="";
    [ObservableProperty] private string _bankAccount="";
    [ObservableProperty] private string _address="";
    [ObservableProperty] private string _email="";
    [ObservableProperty] private string _paymentTerms="0";
    [ObservableProperty] private string _creditLimit="0";
    [ObservableProperty] private bool _active=true;
    [ObservableProperty] private bool _isExpanded;
    [ObservableProperty] private string _productSearch="";
    public int ProductPage {get;private set;}
    private long _productCount;
    public string ProductPageText=>$"商品共 {_productCount} 件 · 第 {ProductPage+1} 页";
    public bool CanPreviousProducts=>ProductPage>0;
    public bool CanNextProducts=>(ProductPage+1)*20<_productCount;
    public string DetailText=>IsExpanded?"收起":"详情";
    partial void OnIsExpandedChanged(bool value)=>OnPropertyChanged(nameof(DetailText));
    public SupplierEditorRow(ShopSupplier supplier)
    {
        Saved=supplier;
        Qualifications.Add(new(this,"business-license","营业执照"));Qualifications.Add(new(this,"tax-registration","税务登记证"));
        Qualifications.Add(new(this,"production-license","生产许可证"));Qualifications.Add(new(this,"inspection-report","产品检验报告"));
        Reset(supplier);
    }
    public void Reset(ShopSupplier supplier)
    {
        Saved=supplier;Revision=supplier.Revision;Name=supplier.Name;Contact=supplier.Contact;Phone=supplier.Phone;CustomerReviews=supplier.CustomerReviews;
        TaxId=supplier.TaxId??"";BankName=supplier.BankName??"";BankAccount=supplier.BankAccount??"";
        Address=supplier.Address??"";Email=supplier.Email??"";PaymentTerms=supplier.PaymentTermsDays.ToString();
        CreditLimit=supplier.CreditLimit.ToString("0.####");Active=supplier.IsActive;
        var notes=new[]{supplier.BusinessLicense,supplier.TaxRegistration,supplier.ProductionLicense,supplier.InspectionReport};
        for(var i=0;i<Qualifications.Count;i++){Qualifications[i].Notes=notes[i];Qualifications[i].Document=supplier.Documents.SingleOrDefault(x=>x.Kind==Qualifications[i].Kind);}
        _selected.Clear();foreach(var product in supplier.Products)_selected[product.Id]=product;
        foreach(var choice in ProductOptions)choice.IsSelected=_selected.ContainsKey(choice.Product.Id);
        OnPropertyChanged(nameof(Id));OnPropertyChanged(nameof(Products));OnPropertyChanged(nameof(SelectedProductsText));
    }
    public void SelectProduct(SupplierProductRef product,bool selected)
    {if(selected)_selected[product.Id]=product;else _selected.Remove(product.Id);OnPropertyChanged(nameof(SelectedProductsText));}
    public void SetProductOptions(ShopProductPage page)
    {
        ProductPage=page.PageIndex;_productCount=page.Count;ProductOptions.Clear();
        foreach(var p in page.Data)ProductOptions.Add(new(this,new(p.Id,p.Name),_selected.ContainsKey(p.Id)));
        OnPropertyChanged(nameof(ProductPageText));OnPropertyChanged(nameof(CanPreviousProducts));OnPropertyChanged(nameof(CanNextProducts));
    }
    public SaveSupplier BuildRequest()
    {
        if(!int.TryParse(PaymentTerms,out var terms)||!decimal.TryParse(CreditLimit,out var credit))
            throw new InvalidOperationException("请填写有效的账期和信用额度。");
        var finance=new SaveSupplierFinance(TaxId,BankName,BankAccount,terms,credit,Address,Email,Active);
        var saved=new SaveSupplierFinance(Saved.TaxId??"",Saved.BankName??"",Saved.BankAccount??"",
            Saved.PaymentTermsDays,Saved.CreditLimit,Saved.Address??"",Saved.Email??"",Saved.IsActive);
        return new(Name,Contact,Phone,Qualifications[0].Notes,Qualifications[1].Notes,Qualifications[2].Notes,
            Qualifications[3].Notes,CustomerReviews,_selected.Keys.ToArray(),Revision){Finance=finance==saved?null:finance};
    }
    public void ApplyDocument(SupplierDocumentUpdate result)
    {
        Revision=result.Revision;Saved=Saved with{Revision=result.Revision,Documents=Saved.Documents.Where(x=>x.Kind!=result.Document.Kind).Append(result.Document).ToList()};
        Qualifications.Single(x=>x.Kind==result.Document.Kind).Document=result.Document;
    }
}

public partial class ShopSuppliersViewModel(IShopSupplierService service,IShopWorkspaceService products,INavigationService navigation,IDialogService dialogs=null):ViewModelBase(navigation)
{
    public ObservableCollection<SupplierEditorRow> Items {get;}=[];
    [ObservableProperty] private ShopDirectoryEntry _currentShop;
    [ObservableProperty] private string _searchText="";
    [ObservableProperty] private bool _isWorking;
    [ObservableProperty] private string _message="";
    private int? _requestedShop;
    private int _page;private long _count;private bool _returningFromProduct;
    private CancellationTokenSource _lifetime=new();
    public bool CanManage=>CurrentShop is not null&&!IsWorking;
    public string PageText=>$"共 {_count} 个供货商 · 第 {_page+1} 页";
    public bool CanPrevious=>CanManage&&_page>0;
    public bool CanNext=>CanManage&&(_page+1)*20<_count;
    partial void OnIsWorkingChanged(bool value){OnPropertyChanged(nameof(CanManage));NotifyPaging();}
    partial void OnCurrentShopChanged(ShopDirectoryEntry value)=>OnPropertyChanged(nameof(CanManage));
    private void NotifyPaging(){OnPropertyChanged(nameof(PageText));OnPropertyChanged(nameof(CanPrevious));OnPropertyChanged(nameof(CanNext));}
    public override void ApplyQueryAttributes(IDictionary<string,object> query)=>_requestedShop=query.TryGetValue("shopId",out var id)?Convert.ToInt32(id):null;
    public override Task InitializeAsync()=>RunAsync(async ct=>
    {
        List<ShopDirectoryEntry> shops;
        try{shops=(await products.GetStoreDirectoryAsync(true,ct)).Where(x=>x.CanManage).ToList();}
        catch{Items.Clear();CurrentShop=null;throw;}
        var id=_requestedShop??CurrencyDisplayState.Current.LastShopId??CurrentShop?.Id;
        var shop=shops.FirstOrDefault(x=>x.Id==id)??(!_requestedShop.HasValue&&shops.Count==1?shops[0]:null);
        if(_returningFromProduct&&shop?.Id==CurrentShop?.Id&&shop is not null){_returningFromProduct=false;return;}
        _returningFromProduct=false;CurrentShop=shop;Items.Clear();_page=0;_count=0;NotifyPaging();
        if(shop is null){Message="请先进入要管理的店铺，再打开供货商。";return;}
        await LoadAsync(0,ct);
    });
    public void Stop()=>_lifetime.Cancel();
    private async Task RunAsync(Func<CancellationToken,Task> action)
    {
        if(IsWorking)return;if(_lifetime.IsCancellationRequested){_lifetime.Dispose();_lifetime=new();}IsWorking=true;Message="";
        try{await action(_lifetime.Token);}
        catch(OperationCanceledException)when(_lifetime.IsCancellationRequested){}
        catch(Exception ex){Message=ex.Message;}
        finally{IsWorking=false;}
    }
    private async Task LoadAsync(int page,CancellationToken ct)
    {
        if(CurrentShop is null)return;var result=await service.GetSuppliersAsync(CurrentShop.Id,SearchText,page,ct);ct.ThrowIfCancellationRequested();
        if(result.Data.Count==0&&page>0){await LoadAsync(Math.Max(0,Math.Min(page-1,(int)((result.Count-1)/20))),ct);return;}
        _page=result.PageIndex;_count=result.Count;Items.Clear();foreach(var item in result.Data)Items.Add(new(item));NotifyPaging();
    }
    [RelayCommand] private Task RefreshAsync()=>RunAsync(ct=>LoadAsync(0,ct));
    [RelayCommand] private Task NextAsync()=>CanNext?RunAsync(ct=>LoadAsync(_page+1,ct)):Task.CompletedTask;
    [RelayCommand] private Task PreviousAsync()=>CanPrevious?RunAsync(ct=>LoadAsync(_page-1,ct)):Task.CompletedTask;
    private async Task ProductOptionsAsync(SupplierEditorRow row,int page,CancellationToken ct)
    {var result=await products.GetStoreProductsAsync(CurrentShop.Id,true,Math.Max(0,page),row.ProductSearch,ct);ct.ThrowIfCancellationRequested();row.SetProductOptions(result);}
    [RelayCommand] private Task AddAsync()=>RunAsync(async ct=>
    {
        if(CurrentShop is null)return;foreach(var item in Items)item.IsExpanded=false;
        var row=Items.FirstOrDefault(x=>x.Id==0);
        if(row is null){row=new(new(0,"","","","","","","","",0,DateTime.UtcNow,[],[]));Items.Insert(0,row);}row.IsExpanded=true;await ProductOptionsAsync(row,0,ct);
    });
    public Task ToggleDetailsAsync(SupplierEditorRow row)=>RunAsync(async ct=>
    {
        if(CurrentShop is null||!Items.Contains(row))return;
        if(row.IsExpanded){row.IsExpanded=false;return;}
        foreach(var item in Items)item.IsExpanded=false;row.IsExpanded=true;await ProductOptionsAsync(row,0,ct);
    });
    public Task LoadProductsAsync(SupplierEditorRow row,int page)=>RunAsync(ct=>CurrentShop is not null&&Items.Contains(row)?ProductOptionsAsync(row,page,ct):Task.CompletedTask);
    public Task SaveAsync(SupplierEditorRow row)=>RunAsync(async ct=>
    {
        if(CurrentShop is null||!Items.Contains(row))return;
        if(string.IsNullOrWhiteSpace(row.Name)||string.IsNullOrWhiteSpace(row.Contact)||string.IsNullOrWhiteSpace(row.Phone))throw new InvalidOperationException("请填写商家名称、联系人和联系电话。");
        var created=row.Id==0;var saved=await service.SaveSupplierAsync(CurrentShop.Id,created?null:row.Id,row.BuildRequest(),ct);ct.ThrowIfCancellationRequested();row.Reset(saved);if(created){_count++;NotifyPaging();}Message="供货商资料及关联商品已保存。";
    });
    public void CancelEdit(SupplierEditorRow row)
    {if(!CanManage||!Items.Contains(row))return;if(row.Id==0)Items.Remove(row);else{row.Reset(row.Saved);row.IsExpanded=false;}}
    public Task DeleteAsync(SupplierEditorRow row)=>RunAsync(async ct=>
    {
        if(CurrentShop is null||!Items.Contains(row))return;
        if(dialogs is null)throw new InvalidOperationException("暂时无法显示删除确认，请重新打开供货商页面。");
        var shopId=CurrentShop.Id;
        var prompt=row.Id==0?"确定移除这个尚未保存的供货商？":$"确定删除“{row.Saved.Name}”（编号 {row.Id}）？\n供货商资料、资质材料及商品关联会一并删除，商品本身会保留。";
        if(!await dialogs.ShowConfirmationAsync(prompt,"删除供货商","删除","取消"))return;
        ct.ThrowIfCancellationRequested();if(CurrentShop?.Id!=shopId||!Items.Contains(row))return;
        if(row.Id==0){Items.Remove(row);Message="未保存的供货商已移除。";return;}
        await service.DeleteSupplierAsync(shopId,row.Id,row.Revision,ct);ct.ThrowIfCancellationRequested();
        Items.Remove(row);_count=Math.Max(0,_count-1);NotifyPaging();
        try{await LoadAsync(_page,ct);Message="供货商已删除，商品已保留。";}
        catch(OperationCanceledException)when(ct.IsCancellationRequested){throw;}
        catch{Message="供货商已删除，列表刷新失败，请点击刷新重试。";}
    });
    public Task UploadAsync(SupplierQualificationEditor qualification,string fileName,byte[] bytes)=>RunAsync(async ct=>
    {
        var row=qualification.Owner;if(CurrentShop is null||!Items.Contains(row))return;
        if(row.Id==0)throw new InvalidOperationException("请先保存供货商，再上传资质材料。");
        var result=await service.UploadSupplierDocumentAsync(CurrentShop.Id,row.Id,qualification.Kind,row.Revision,fileName,bytes,ct);ct.ThrowIfCancellationRequested();row.ApplyDocument(result);Message="资质材料已保存，其它未保存的输入已保留。";
    });
    public async Task<SupplierDocumentContent> DownloadAsync(SupplierQualificationEditor qualification)
    {
        SupplierDocumentContent result=null;await RunAsync(async ct=>
        {if(CurrentShop is not null&&Items.Contains(qualification.Owner)&&qualification.Document is not null){var bytes=await service.GetSupplierDocumentAsync(CurrentShop.Id,qualification.Owner.Id,qualification.Kind,ct);ct.ThrowIfCancellationRequested();result=bytes;}});return result;
    }
    public async Task OpenProductAsync(SupplierProductRef product)
    {
        if(!CanManage||!Items.Any(x=>x.Products.Any(p=>p.Id==product.Id)))return;
        try{_returningFromProduct=true;await NavigationService.NavigateToAsync("ShopWorkspace",new Dictionary<string,object>{{"manage",true},{"section","shop-products"},{"shopId",CurrentShop.Id},{"productId",product.Id}});}
        catch(Exception ex){_returningFromProduct=false;Message=ex.Message;}
    }
}
