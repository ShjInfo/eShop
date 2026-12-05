using eShop.ClientApp.Services.Shops;
using eShop.StoreCommerce;

namespace eShop.ClientApp.Views;

internal sealed class ShopListingPresentationPage : ContentPageBase
{
    private readonly int shopId;
    private readonly ShopRegistrationService shop;
    private readonly string kind;
    private readonly string id;
    private readonly ListingEditTemplate template;
    private readonly ListingEditDraft? draft;
    private readonly VerticalStackLayout panel = new() { Spacing = 10 };
    private readonly Label status = BusinessPageTypography.Body("");
    private ListingGallery gallery = new(0, []);
    private CancellationTokenSource? appearance;
    private bool busy;
    private bool detail;

    public ShopListingPresentationPage(int shopId, ShopRegistrationService shop, string kind, string id,
        ListingEditTemplate template, ListingEditDraft? draft)
    {
        this.shopId = shopId;
        this.shop = shop;
        this.kind = kind;
        this.id = id;
        this.template = template;
        this.draft = draft;
        Title = draft is null ? "编辑图集" : "上架草稿预览";
        BusinessPageTypography.ApplyPageTitle(this);
        PageContextHeader.SetOperationsShop(this, shopId);
#if ESHOP_LISTING_ACCEPTANCE
        PageContextHeader.SetCustom(this);
#endif
        Content = new ScrollView
        {
            Content = new VerticalStackLayout { Padding = 16, Spacing = 12, MaximumWidthRequest = 650, Children = { status, panel } }
        };
    }

#if ESHOP_LISTING_ACCEPTANCE
    protected override bool RefreshCurrencyOnAppearing => false;
#endif

    protected override async void OnAppearing()
    {
        base.OnAppearing();
        appearance = new();
        await RunAsync(RefreshAsync);
    }

    protected override void OnDisappearing()
    {
        appearance?.Cancel();
        appearance?.Dispose();
        appearance = null;
        panel.Children.Clear();
        base.OnDisappearing();
    }

    private async Task RefreshAsync(CancellationToken ct)
    {
        gallery = await shop.GetListingGalleryAsync(shopId, kind, id, ct);
        ct.ThrowIfCancellationRequested();
        if (draft is null) RenderGallery();
        else await RenderPreviewAsync(ct);
    }

    private async Task RenderPreviewAsync(CancellationToken ct)
    {
        var saved = draft!;
        var information = ListingDraftPreview.IsInformation(template);
        var primary = gallery.Images.SingleOrDefault(image => image.IsPrimary);
        var sample = primary is null ? gallery.Samples.FirstOrDefault() : null;
        panel.Children.Clear();
        panel.Children.Add(Action("店铺上架编辑", _ => Navigation.PopAsync()));
        panel.Children.Add(Action(detail ? "商汇方卡" : information ? "信息详情" : "商品详情", async token =>
        {
            detail = !detail;
            await RenderPreviewAsync(token);
        }));
        panel.Children.Add(BusinessPageTypography.Section(detail ? information ? "信息详情" : "商品详情" : "商汇方卡"));
        panel.Children.Add(BusinessPageTypography.Body("本店草稿 · 仅店主可见 · 未发布"));
        if (sample is not null) panel.Children.Add(BusinessPageTypography.Body("当前显示示例图，图集主图待设置。"));
        if ((primary?.ImageKey ?? sample?.ImageKey) is { } key)
            await ShowImageAsync(panel, key, sample is not null, detail ? 320 : 180, ct);
        else panel.Children.Add(BusinessPageTypography.Body("主图待设置"));
        panel.Children.Add(BusinessPageTypography.Section(saved.Title));
        panel.Children.Add(BusinessPageTypography.Body(template.Name));
        var prices = ListingDraftPreview.Prices(template, saved);
        foreach (var price in detail ? prices : prices.Take(1))
            panel.Children.Add(BusinessPageTypography.Body(ListingDraftPreview.FieldText(price, saved)));
#if DEBUG
        if(detail && template.Code=="S22")
            panel.Children.Add(Action("提交录音并获取报价",_=>Navigation.PushAsync(new TranscriptIntakePage(shop,shopId,saved.DraftKey))));
#endif
        if (detail)
            foreach (var field in ListingDraftPreview.Details(template, saved))
                panel.Children.Add(BusinessPageTypography.Body(ListingDraftPreview.FieldText(field, saved)));
    }

    private void RenderGallery()
    {
        panel.Children.Clear();
        panel.Children.Add(BusinessPageTypography.Section(template.Name));
        var keys = gallery.Images.OrderBy(image => image.DisplayOrder).Select(image => image.ImageKey).ToArray();
        var primary = gallery.Images.SingleOrDefault(image => image.IsPrimary)?.ImageKey;
        if (keys.Length == 0) panel.Children.Add(BusinessPageTypography.Body("主图待设置"));
        for (var i = 0; i < keys.Length; i++)
        {
            var index = i;
            var key = keys[i];
            var row = new VerticalStackLayout { Spacing = 6 };
            var photo = new VerticalStackLayout();
            row.Children.Add(BusinessPageTypography.Section($"第 {index + 1} 张" + (key == primary ? " · 主图" : "")));
            row.Children.Add(Action("查看图片", token => ShowImageAsync(photo, key, false, 180, token)));
            row.Children.Add(photo);
            if (key != primary)
                row.Children.Add(Action("设为主图", token => SaveAsync(keys, key, token)));
            if (index > 0)
                row.Children.Add(Action("前移一位", token =>
                {
                    var reordered = (Guid[])keys.Clone();
                    (reordered[index - 1], reordered[index]) = (reordered[index], reordered[index - 1]);
                    return SaveAsync(reordered, primary, token);
                }));
            row.Children.Add(Action("移除图片", async token =>
            {
                if (!await DisplayAlertAsync("移除图片", "从当前图集移除这张图片？", "移除", "保留")) return;
                var remaining = keys.Where(value => value != key).ToArray();
                await SaveAsync(remaining, key == primary ? remaining.Select(value => (Guid?)value).FirstOrDefault() : primary, token);
            }));
            panel.Children.Add(row);
        }

        if (keys.Length < ListingGallery.ImageLimit)
            panel.Children.Add(Action("上传图片", UploadAsync));
        foreach (var sample in gallery.Samples)
        {
            panel.Children.Add(BusinessPageTypography.Section(sample.Name + " · 示例图"));
            var photo = new VerticalStackLayout();
            panel.Children.Add(Action("查看示例图", token => ShowImageAsync(photo, sample.ImageKey, true, 180, token)));
            panel.Children.Add(photo);
            if (!keys.Contains(sample.ImageKey) && keys.Length < ListingGallery.ImageLimit)
                panel.Children.Add(Action("添加到图集", async token =>
                {
                    await shop.AddListingSampleAsync(shopId, kind, id, sample.ImageKey, gallery.Revision, token);
                    await RefreshAsync(token);
                    status.Text = "已添加到图集。";
                }));
        }
    }

    private async Task ShowImageAsync(VerticalStackLayout container, Guid key, bool sample, int size, CancellationToken ct)
    {
        var bytes = await shop.GetListingImageAsync(shopId, kind, id, key, sample, ct);
        ct.ThrowIfCancellationRequested();
        if (container != panel) container.Children.Clear();
        container.Children.Add(new Image
        {
            Source = ImageSource.FromStream(() => new MemoryStream(bytes, writable: false)),
            WidthRequest = size, HeightRequest = size, Aspect = Aspect.AspectFill, HorizontalOptions = LayoutOptions.Start,
            AutomationId = container == panel ? "listing-draft-primary" : null
        });
    }

    private async Task SaveAsync(Guid[] keys, Guid? primary, CancellationToken ct)
    {
        await shop.SaveListingGalleryAsync(shopId, kind, id, new(gallery.Revision, keys, primary), ct);
        await RefreshAsync(ct);
        status.Text = "图集已保存。";
    }

    private async Task UploadAsync(CancellationToken ct)
    {
        var file = await FilePicker.Default.PickAsync(new PickOptions { PickerTitle = "选择商品图片", FileTypes = FilePickerFileType.Images });
        if (file is null) return;
        ct.ThrowIfCancellationRequested();
        await using var input = await file.OpenReadAsync();
        using var output = new MemoryStream();
        var buffer = new byte[64 * 1024];
        int count;
        while ((count = await input.ReadAsync(buffer, ct)) > 0)
        {
            if (output.Length + count > ListingGallery.ImageByteLimit)
                throw new InvalidOperationException("每张图片最多 10 MB。");
            await output.WriteAsync(buffer.AsMemory(0, count), ct);
        }
        await shop.UploadListingImageAsync(shopId, kind, id, Guid.NewGuid(), gallery.Revision, output.ToArray(), ct);
        await RefreshAsync(ct);
        status.Text = "图片已上传。";
    }

    private Button Action(string text, Func<CancellationToken, Task> handler)
    {
        var button = new Button { Text = text, FontSize = BusinessPageTypography.BodySize, HorizontalOptions = LayoutOptions.Start };
        button.Clicked += async (_, _) => await RunAsync(handler);
        return button;
    }

    private async Task RunAsync(Func<CancellationToken, Task> handler)
    {
        if (busy || appearance is null) return;
        busy = true;
        var ct = appearance.Token;
        status.Text = "";
        try { await handler(ct); }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { }
        catch (InvalidOperationException e) { if (!ct.IsCancellationRequested) status.Text = e.Message; }
        catch (Exception e) when (e is HttpRequestException or System.Text.Json.JsonException or TaskCanceledException or IOException)
        { if (!ct.IsCancellationRequested) status.Text = "暂时无法读取或保存图集，请重新打开后核对。"; }
        finally { busy = false; }
    }
}
