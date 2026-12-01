using System.Globalization;
using eShop.ClientApp.Services.Images;
using eShop.ClientApp.Services.Shops;

namespace eShop.ClientApp.Views;

internal sealed class ShopStorefrontEditor : ContentPage
{
    protected override bool OnBackButtonPressed() => TaskPageNavigation.HandleSystemBack(this) || base.OnBackButtonPressed();
    private readonly int _shopId;
    private readonly string _shopName;
    private readonly ShopRegistrationService _service;
    private readonly IImagePreparationService _images;
    private readonly Editor _announcement = new() { Placeholder = "最多 200 字", MaxLength = 200, AutoSize = EditorAutoSizeOption.TextChanges };
    private readonly Picker _theme = new() { Title = "主题色", ItemsSource = new[] { "默认", "青绿", "靛蓝", "赭色", "紫色", "石板灰" } };
    private static readonly string[] Colors = [null, "#155E63", "#1E3A8A", "#7C2D12", "#593D79", "#334155"];
    private readonly Entry _search = new() { Placeholder = "搜索已上架商品" };
    private readonly Label _status = new() { LineBreakMode = LineBreakMode.WordWrap };
    private readonly VerticalStackLayout _results = new() { Spacing = 6 };
    private readonly VerticalStackLayout _selected = new() { Spacing = 6 };
    private readonly VerticalStackLayout _preview = new() { Spacing = 8 };
    private readonly VerticalStackLayout _editor = new() { Spacing = 12 };
    private readonly List<StorefrontProduct> _featured = [];
    private StorefrontView _loaded;
    private byte[] _logo;
    private byte[] _cover;
    private byte[] _newLogo;
    private byte[] _newCover;
    private Guid? _logoKey;
    private Guid? _coverKey;
    private bool _wide;
    private bool _busy;
    private int _resultPage;
    private string _searchTerm = "";

    internal ShopStorefrontEditor(int shopId, string shopName, ShopRegistrationService service, IImagePreparationService images)
    {
        _shopId = shopId;
        _shopName = shopName;
        _service = service;
        _images = images;
        Title = "店铺主页装修";
        _editor.Children.Add(new Label { Text = "店招与封面 · JPG、PNG、WebP，每张不超过 2 MB" });
        _editor.Children.Add(Buttons(Button("上传 Logo", () => PickAsync(true)), Button("清除 Logo", () => ClearAsync(true)),
            Button("上传封面", () => PickAsync(false)), Button("清除封面", () => ClearAsync(false))));
        _editor.Children.Add(new Label { Text = "公告" });
        _editor.Children.Add(_announcement);
        _editor.Children.Add(_theme);
        _editor.Children.Add(new Label { Text = "轮播图片 · 最多 6 张，同一商品可选多张，按下方顺序显示" });
        _editor.Children.Add(_selected);
        _editor.Children.Add(_search);
        _editor.Children.Add(Button("搜索商品", () => SearchAsync(0)));
        _editor.Children.Add(_results);
        _editor.Children.Add(Buttons(Button("手机预览", () => PreviewAsync(false)), Button("桌面预览", () => PreviewAsync(true))));
        _editor.Children.Add(new ScrollView { Orientation = ScrollOrientation.Horizontal, Content = _preview });
        _editor.Children.Add(Buttons(Button("保存", SaveAsync), TaskPageNavigation.CreateButton(this,"取消")));
        Content = new ScrollView { Content = new VerticalStackLayout { Padding = 20, Spacing = 12, Children = { _status, _editor } } };
        _announcement.TextChanged += (_, _) => RenderPreview();
        _theme.SelectedIndexChanged += (_, _) => RenderPreview();
        _editor.IsVisible = false;
        TaskPageNavigation.Attach(this, "返回店铺", "//Main/Catalog", mayLeave: async () =>
        {
            if (_busy && _loaded is not null) throw new InvalidOperationException("装修操作正在处理，请稍后再返回。");
            bool dirty = _loaded is not null && ((_announcement.Text??"") != (_loaded.Announcement??"") || SelectedColor != _loaded.ThemeColor ||
                _logoKey != _loaded.LogoKey || _coverKey != _loaded.CoverKey || _newLogo is not null || _newCover is not null ||
                !_featured.Select(x=>(x.Id,x.ImageKey)).SequenceEqual(_loaded.Slides.Select(x=>(x.Id,x.ImageKey))));
            return !dirty || await DisplayAlertAsync("装修尚未保存", "是否离开并放弃本次未保存修改？", "离开", "继续编辑");
        });
    }

    protected override async void OnAppearing()
    {
        base.OnAppearing();
        if (_loaded is null)
            await RunAsync(LoadAsync);
    }

    private async Task LoadAsync()
    {
        var draft = await _service.ReadStorefrontAsync(_shopId, true, CancellationToken.None);
        await PopulateAsync(draft);
        _editor.IsVisible = true;
    }

    private async Task PopulateAsync(StorefrontView draft)
    {
        var logo = draft.LogoKey is { } logoKey ? await _service.ReadStorefrontImageAsync(_shopId, logoKey, CancellationToken.None) : null;
        var cover = draft.CoverKey is { } coverKey ? await _service.ReadStorefrontImageAsync(_shopId, coverKey, CancellationToken.None) : null;
        _loaded = draft;
        _logoKey = draft.LogoKey;
        _coverKey = draft.CoverKey;
        _logo = logo;
        _cover = cover;
        _newLogo = _newCover = null;
        _featured.Clear();
        _featured.AddRange(draft.Slides);
        _announcement.Text = draft.Announcement;
        _theme.SelectedIndex = Math.Max(0, Array.IndexOf(Colors, draft.ThemeColor));
        RenderFeatured();
        _status.Text = draft.Hidden ? $"装修已被平台下架。{draft.ModerationReason}" : "";
    }

    private async Task PickAsync(bool logo)
    {
        var image = await _images.PickAndPrepareAsync(ImageOwnerType.Shop, _shopId, ImageSize.Original);
        if (image is null) return;
        if (image.Content.Length > 2 * 1024 * 1024 ||
            image.ContentType is not ("image/jpeg" or "image/png" or "image/webp"))
            throw new FormatException("请选择不超过 2 MB 的 JPG、PNG 或 WebP 图片。");
        if (logo) _newLogo = _logo = image.Content;
        else _newCover = _cover = image.Content;
        RenderPreview();
    }

    private Task ClearAsync(bool logo)
    {
        if (logo) { _logoKey = null; _newLogo = _logo = null; }
        else { _coverKey = null; _newCover = _cover = null; }
        RenderPreview();
        return Task.CompletedTask;
    }

    private async Task SearchAsync(int page)
    {
        if (page == 0) _searchTerm = _search.Text ?? "";
        var rows = await _service.ReadFeaturedOptionsAsync(_shopId, _searchTerm, CancellationToken.None);
        _resultPage = page;
        _results.Children.Clear();
        foreach (var product in rows)
        {
            _results.Children.Add(Button($"添加 {product.Name} · {product.ImageLabel??"当前主图"}", () =>
            {
                if (_featured.Any(row => row.Id == product.Id&&row.ImageKey==product.ImageKey)) return Task.CompletedTask;
                if (_featured.Count >= 6) throw new FormatException("最多可选择 6 张商品图片。");
                _featured.Add(product);
                RenderFeatured();
                return Task.CompletedTask;
            }));
        }
        if (rows.Length == 0)
            _results.Children.Add(new Label { Text = "未找到已上架商品。" });
        _results.Children.Add(new Label { Text = "最多显示50件匹配商品的可用图片，同一商品可选多张，可输入名称缩小范围。", FontSize = 12 });
    }

    private void RenderFeatured()
    {
        _selected.Children.Clear();
        for (var i = 0; i < _featured.Count; i++)
        {
            var index = i;
            var up = Button("上移", () => MoveAsync(index, index - 1));
            var down = Button("下移", () => MoveAsync(index, index + 1));
            up.IsEnabled = index > 0;
            down.IsEnabled = index + 1 < _featured.Count;
            _selected.Children.Add(new Image{WidthRequest=64,HeightRequest=48,Aspect=Aspect.AspectFit,Source=_service.StorefrontProductImageUrl(_shopId,_featured[index].Id,_featured[index].ImageKey)});
            _selected.Children.Add(new Label { Text = $"{index + 1}. {_featured[index].Name} · {_featured[index].ImageLabel??"所选图片"}" });
            _selected.Children.Add(Buttons(up, down, Button("移除", () =>
            {
                _featured.RemoveAt(index);
                RenderFeatured();
                return Task.CompletedTask;
            })));
        }
        RenderPreview();
    }

    private Task MoveAsync(int from, int to)
    {
        (_featured[from], _featured[to]) = (_featured[to], _featured[from]);
        RenderFeatured();
        return Task.CompletedTask;
    }

    private Task PreviewAsync(bool wide)
    {
        _wide = wide;
        RenderPreview();
        return Task.CompletedTask;
    }

    private void RenderPreview()
    {
        _preview.Children.Clear();
        _preview.WidthRequest = _wide ? 720 : 300;
        var accent = Color.FromArgb(SelectedColor ?? "#155E63");
        _preview.Children.Add(new Label { Text = _wide ? "桌面预览" : "手机预览", FontAttributes = FontAttributes.Bold });
        var banner = new Grid { HeightRequest = _wide ? 126 : 92, BackgroundColor = accent };
        if (_cover is { } cover)
            banner.Children.Add(new Image { Source = ImageSource.FromStream(() => new MemoryStream(cover)), Aspect = Aspect.AspectFill });
        _preview.Children.Add(banner);
        var identity = new ShopBrandView { ShopName = _shopName,
            Logo = _logo is { } logo ? ImageSource.FromStream(() => new MemoryStream(logo)) : null };
        _preview.Children.Add(identity);
        if (!string.IsNullOrWhiteSpace(_announcement.Text))
            _preview.Children.Add(new Label { Text = _announcement.Text, LineBreakMode = LineBreakMode.WordWrap });
        if (_featured.Count != 0)
            _preview.Children.Add(new Label { Text = "轮播图片\n" + string.Join(" · ", _featured.Select(item => item.Name)) });
    }

    private static Color ColorsWhite => Microsoft.Maui.Graphics.Colors.White;
    private string SelectedColor => _theme.SelectedIndex < 0 ? null : Colors[_theme.SelectedIndex];

    private async Task SaveAsync()
    {
        var saved = await _service.SaveStorefrontAsync(_shopId, new(_loaded.Revision, _announcement.Text, SelectedColor,
            _featured.Select(item => item.Id).Distinct().ToArray(), _logoKey, _coverKey, _newLogo, _newCover,_featured.Select(item=>new StorefrontSlideSelection(item.Id,item.ImageKey)).ToArray()), CancellationToken.None);
        _loaded = saved;
        await Navigation.PopAsync();
    }

    private Button Button(string text, Func<Task> action)
    {
        var button = new Button { Text = text, BackgroundColor = Color.FromArgb("#155E63"),
            TextColor = Microsoft.Maui.Graphics.Colors.White, HorizontalOptions = LayoutOptions.Start };
        button.Clicked += async (_, _) => await RunAsync(action);
        return button;
    }

    private static FlexLayout Buttons(params Button[] buttons)
    {
        var layout = new FlexLayout { Wrap = Microsoft.Maui.Layouts.FlexWrap.Wrap };
        foreach (var button in buttons)
        {
            button.Margin = new Thickness(0, 0, 8, 5);
            layout.Children.Add(button);
        }
        return layout;
    }

    private async Task RunAsync(Func<Task> action)
    {
        if (_busy) return;
        _busy = true;
        try { await action(); }
        catch (Exception error) when (error is ShopOperationsRequestException or FormatException or InvalidDataException or HttpRequestException)
        {
            _status.Text = error.Message;
            if (_editor.IsVisible) await DisplayAlertAsync("店铺主页装修", error.Message, "知道了");
        }
        finally { _busy = false; }
    }
}
