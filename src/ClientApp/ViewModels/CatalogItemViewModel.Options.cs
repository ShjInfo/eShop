using System.Collections.ObjectModel;
using System.Globalization;
using eShop.ClientApp.Models.Catalog;
using eShop.ClientApp.Services.Catalog;
using eShop.ClientApp.Services.Shops;

namespace eShop.ClientApp.ViewModels;

public sealed record CatalogDetailOption(Guid Id, string Name, Guid? ImageKey = null)
{
    public override string ToString() => Name;
}

public partial class CatalogDetailOptionRow : ObservableObject
{
    public string Name { get; init; }
    public bool Required { get; init; }
    public string Caption => Name + (Required ? " *" : "");
    public ObservableCollection<CatalogDetailOption> Options { get; } = [];
    [ObservableProperty] private CatalogDetailOption _selected;
    partial void OnSelectedChanged(CatalogDetailOption oldValue, CatalogDetailOption newValue)
    {
        // A native Picker can transiently clear SelectedItem while attaching its ItemsSource.
        // Optional attributes have an explicit "不选" option; null must not erase a saved choice.
        if (newValue is null && oldValue is not null) Selected = oldValue;
    }
}

public partial class CatalogDetailPhoto : ObservableObject
{
    public Guid? Key { get; init; }
    public Guid? ValueId { get; init; }
    public string Caption { get; init; }
    [ObservableProperty] [NotifyPropertyChangedFor(nameof(HasPhoto)), NotifyPropertyChangedFor(nameof(MissingPhoto))]
    private ImageSource _source;
    [ObservableProperty] private bool _isSelected;
    public bool HasPhoto => Source is not null;
    public bool MissingPhoto => !HasPhoto;
}

public partial class CatalogItemViewModel
{
    private readonly IShopWorkspaceService _galleryService;
    private CatalogDetailSelection _selection = new();
    private readonly List<CatalogDetailPhoto> _gallery = [];
    private CancellationTokenSource _galleryCancellation;
    private long _galleryVersion;
    private bool _loadingGallery, _galleryLoaded;
    private ImageSource _primaryPhoto;
    private Func<Guid[], Task> _addSelectionAction;
    public ObservableCollection<CatalogDetailOptionRow> OptionRows { get; } = [];
    public ObservableCollection<CatalogDetailPhoto> PhotoChoices { get; } = [];
    public bool HasOptions => OptionRows.Count > 0;
    public bool HasSeveralPhotos => _gallery.Count > 1;
    public string SelectedOptionsText => string.Join(" / ", OptionRows.Where(row => row.Selected is { Id: var id } && id != Guid.Empty)
        .Select(row => row.Name + "：" + row.Selected.Name));
    [ObservableProperty] private ImageSource _selectedPhoto;
    [ObservableProperty] private string _photoCaption = "商品主图";
    [ObservableProperty] private string _galleryMessage = "";
    [ObservableProperty] private string _selectionProblem = "";
    [ObservableProperty] private decimal? _selectedUnitPrice;
    [ObservableProperty] private decimal _selectedBasePrice;
    public string SelectionPriceText => SelectedUnitPrice is { } price
        ? Services.Theme.CurrencyDisplayState.Current.Format(price)
        : Services.Theme.CurrencyDisplayState.Current.Format(CatalogItem?.DisplayPrice ?? 0) + " 起";
    public string SelectionPriceCaption => SelectedUnitPrice is null ? "起价" : "售价";

    private void ConfigureChoices()
    {
        _galleryCancellation?.Cancel(); _galleryLoaded = false; _loadingGallery = false; ++_galleryVersion;
        GalleryMessage = "";
        foreach (var row in OptionRows) row.PropertyChanged -= OptionChanged;
        OptionRows.Clear(); _gallery.Clear(); PhotoChoices.Clear();
        _primaryPhoto = (ImageSource)new Converters.ProductPictureSourceConverter().Convert(CatalogItem?.PictureUri,
            typeof(ImageSource), null, CultureInfo.CurrentCulture);
        SelectedPhoto = _primaryPhoto; PhotoCaption = "商品主图";
        foreach (var group in (CatalogItem?.Variants?.Values ?? []).GroupBy(value => value.Attribute, StringComparer.OrdinalIgnoreCase))
        {
            var row = new CatalogDetailOptionRow { Name = group.Key, Required = group.Any(value => value.Required) };
            if (!row.Required) row.Options.Add(new(Guid.Empty, "不选"));
            foreach (var value in group)
                row.Options.Add(new(value.Id, value.Kind == 2 ? (value.Value == "true" ? "是" : "否") : value.Value, value.ImageKey));
            row.Selected = row.Options.FirstOrDefault(option => _selection.ValueIds.Contains(option.Id))
                ?? (row.Required ? null : row.Options[0]);
            row.PropertyChanged += OptionChanged;
            OptionRows.Add(row);
        }
        _gallery.Add(new() { Caption = "商品主图", Source = _primaryPhoto });
        RebuildPhotoChoices(); RefreshSelectionPrice();
        OnPropertyChanged(nameof(HasOptions));
    }
    private void OptionChanged(object sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (e.PropertyName != nameof(CatalogDetailOptionRow.Selected)) return;
        RefreshSelectionPrice();
        if (sender is CatalogDetailOptionRow { Selected: { Id: var id } })
        {
            var photo = PhotoChoices.FirstOrDefault(image => image.ValueId == id);
            if (photo is not null) SelectPhoto(photo);
        }
    }
    public void RefreshSelectionPrice()
    {
        _selection.ValueIds = OptionRows.Where(row => row.Selected is { Id: var id } && id != Guid.Empty)
            .Select(row => row.Selected.Id).Order().ToArray();
        var quote = CatalogSelectionPrice.Quote(CatalogItem?.Price ?? 0, CatalogItem?.Variants, _selection.ValueIds, DateTimeOffset.UtcNow);
        SelectedUnitPrice = quote.Price; SelectedBasePrice = quote.BasePrice; SelectionProblem = quote.Problem;
        OnPropertyChanged(nameof(SelectionPriceText)); OnPropertyChanged(nameof(SelectedOptionsText));
        OnPropertyChanged(nameof(SelectionPriceCaption));
        OnPropertyChanged(nameof(CanAddToCart));
    }
    private void RebuildPhotoChoices()
    {
        PhotoChoices.Clear();
        var model = OptionRows.FirstOrDefault(row => row.Name.Contains("型号", StringComparison.OrdinalIgnoreCase)
            || row.Name.Contains("model", StringComparison.OrdinalIgnoreCase)) ?? OptionRows.FirstOrDefault();
        foreach (var option in model?.Options.Where(option => option.Id != Guid.Empty) ?? [])
            PhotoChoices.Add(new() { Key = option.ImageKey, ValueId = option.Id, Caption = option.Name,
                Source = _gallery.FirstOrDefault(image => image.Key is not null && image.Key == option.ImageKey)?.Source });
        foreach (var photo in _gallery)
            if (photo.Key is null || !PhotoChoices.Any(choice => choice.Key == photo.Key)) PhotoChoices.Add(photo);
        OnPropertyChanged(nameof(HasSeveralPhotos));
    }
    [RelayCommand]
    private void SelectPhoto(CatalogDetailPhoto photo)
    {
        if (photo is null) return;
        foreach (var choice in PhotoChoices) choice.IsSelected = ReferenceEquals(choice, photo);
        SelectedPhoto = photo.Source ?? _primaryPhoto;
        PhotoCaption = photo.ValueId is not null && photo.Source is null ? photo.Caption + "（暂无专属图，显示主图）" : photo.Caption;
        if (photo.ValueId is { } id)
        {
            var row = OptionRows.FirstOrDefault(group => group.Options.Any(option => option.Id == id));
            var option = row?.Options.FirstOrDefault(option => option.Id == id);
            if (row is not null && !ReferenceEquals(row.Selected, option)) row.Selected = option;
        }
    }
    [RelayCommand] private void NextPhoto() => MovePhoto(1);
    [RelayCommand] private void PreviousPhoto() => MovePhoto(-1);
    private void MovePhoto(int delta)
    {
        if (_gallery.Count < 2) return;
        var index = _gallery.FindIndex(photo => ReferenceEquals(photo.Source, SelectedPhoto));
        SelectPhoto(_gallery[(index + delta + _gallery.Count) % _gallery.Count]);
    }
    public override async Task InitializeAsync()
    {
        if (_galleryService is null || CatalogItem?.ShopId is not > 0 || _galleryLoaded || _loadingGallery) return;
        _loadingGallery = true;
        _galleryCancellation = new(); var ct = _galleryCancellation.Token;
        var version = _galleryVersion; var item = CatalogItem; var scope = _customers?.Current.Scope;
        bool Current() => version == _galleryVersion && !ct.IsCancellationRequested &&
            (scope is null || _customers.IsCurrent(scope));
        try
        {
            var rows = await _galleryService.GetPublishedProductGalleryAsync(item.ShopId, item.Id, ct);
            if (!Current()) return;
            long total = 0; var photos = new List<CatalogDetailPhoto>();
            foreach (var row in rows.OrderBy(row => row.DisplayOrder).Take(20))
            {
                var bytes = await _galleryService.GetPublishedProductGalleryPhotoAsync(item.ShopId, item.Id, row.ImageKey, ct);
                if (!Current()) return;
                if (bytes is not { Length: > 0 } || bytes.Length > 10 * 1024 * 1024 || total + bytes.Length > 32 * 1024 * 1024) continue;
                total += bytes.Length;
                photos.Add(new() { Key = row.ImageKey, Caption = $"商品图 {photos.Count + 1}", Source = ImageSource.FromStream(() => new MemoryStream(bytes, writable: false)) });
            }
            if (!Current()) return;
            if (photos.Count > 0) { _gallery.Clear(); _gallery.AddRange(photos); }
            RebuildPhotoChoices();
            var model = PhotoChoices.FirstOrDefault(photo => photo.ValueId is { } id && _selection.ValueIds.Contains(id));
            if (model is not null) SelectPhoto(model);
            else if (PhotoCaption == "商品主图") SelectPhoto(_gallery.First());
            _galleryLoaded = true;
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { }
        catch (Exception) { if (Current()) GalleryMessage = "商品多图暂未加载，仍可查看主图和选择规格。"; }
        finally { if (version == _galleryVersion) _loadingGallery = false; }
    }
}
