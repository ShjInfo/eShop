using eShop.ClientApp.Models.Shops;
using eShop.ClientApp.Services.Shops;

namespace eShop.ClientApp.Views;

internal static class ShopApplicationImageViewer
{
    public static async Task<ShopApplicationImage> PickAsync()
    {
        var file = await FilePicker.Default.PickAsync(new PickOptions { PickerTitle = "选择 JPG 或 PNG 图片（最多 5 MB）", FileTypes = FilePickerFileType.Images });
        if (file is null) return null;
        var extension = Path.GetExtension(file.FileName).ToLowerInvariant();
        if (extension is not (".jpg" or ".jpeg" or ".png")) throw new InvalidOperationException("请选择 JPG 或 PNG 图片。");
        await using var source = await file.OpenReadAsync();
        using var bytes = new MemoryStream();
        var buffer = new byte[8192];
        int count;
        while ((count = await source.ReadAsync(buffer)) > 0)
        {
            if (bytes.Length + count > 5 * 1024 * 1024) throw new InvalidOperationException("每张图片不能超过 5 MB。");
            bytes.Write(buffer,0,count);
        }
        if (bytes.Length == 0) throw new InvalidOperationException("图片文件为空，请重新选择。");
        var content = bytes.ToArray();
        var png = content.Length >= 8 && content.AsSpan(0,8).SequenceEqual(new byte[] {137,80,78,71,13,10,26,10});
        var jpg = content.Length >= 4 && content[0] == 255 && content[1] == 216;
        if (!(extension == ".png" ? png : jpg)) throw new InvalidOperationException("图片内容与文件格式不符，请重新选择。");
        return new ShopApplicationImage(file.FileName,content);
    }

    public static async Task OpenAsync(Page parent,IShopApplicationService service,Guid applicationId,Button button)
    {
        try
        {
            button.IsEnabled = false;
            var image = await service.GetApplicationImageAsync(applicationId,button.CommandParameter?.ToString() ?? "",CancellationToken.None);
            var page = new ContentPage { Title = image.FileName };
            var close = new Button { Text = "关闭图片" };
            close.Clicked += async (_,_) => await parent.Navigation.PopModalAsync();
            var view = new Image { Source = ImageSource.FromStream(() => new MemoryStream(image.Content,false)), Aspect = Aspect.AspectFit };
            var grid = new Grid { RowDefinitions = [new RowDefinition(GridLength.Auto),new RowDefinition(GridLength.Auto),new RowDefinition(GridLength.Star)], Padding = 12, RowSpacing = 12 };
            grid.Add(close); grid.Add(new Label { Text = image.FileName, LineBreakMode = LineBreakMode.WordWrap },0,1); grid.Add(view,0,2);
            page.Content = grid;
            await parent.Navigation.PushModalAsync(page);
        }
        catch (Exception ex) { await parent.DisplayAlertAsync("查看图片",ex is HttpRequestException ? "图片加载失败，请检查网络后重试。" : ex.Message,"确定"); }
        finally { button.IsEnabled = true; }
    }
}
