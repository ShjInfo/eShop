using eShop.ClientApp.Models.Shops;
using eShop.ClientApp.Services.Shops;

namespace eShop.ClientApp.Views;

internal static class ShopAgreementArchiveViewer
{
    public static async Task<ShopApplicationFile> PickAsync()
    {
        var file = await FilePicker.Default.PickAsync(new PickOptions { PickerTitle = "选择已签署协议（PDF、JPG、PNG，最多 5 MB）" });
        if (file is null) return null;
        var type = Path.GetExtension(file.FileName).ToLowerInvariant() switch { ".pdf" => "application/pdf", ".png" => "image/png", ".jpg" or ".jpeg" => "image/jpeg", _ => null };
        if (type is null) throw new InvalidOperationException("请选择 PDF、JPG 或 PNG 文件。");
        using var bytes = new MemoryStream(); await using var input = await file.OpenReadAsync();
        var buffer = new byte[8192]; int count;
        while ((count = await input.ReadAsync(buffer)) > 0)
        {
            if (bytes.Length + count > 5242880) throw new InvalidOperationException("已签协议文件不能超过 5 MB。");
            bytes.Write(buffer,0,count);
        }
        if (bytes.Length == 0) throw new InvalidOperationException("文件为空，请重新选择。");
        return new(file.FileName,bytes.ToArray(),type);
    }

    public static async Task OpenAsync(Page parent,IShopApplicationService service,Guid id,Button button)
    {
        try
        {
            button.IsEnabled = false;
            var file = await service.GetAgreementArchiveAsync(id,button.CommandParameter?.ToString() ?? "",CancellationToken.None);
            if (file.ContentType == "application/pdf")
            {
                var path = Path.Combine(FileSystem.CacheDirectory,"agreement-"+Guid.NewGuid().ToString("N")+".pdf");
                await File.WriteAllBytesAsync(path,file.Content);
                if (!await Launcher.Default.OpenAsync(new OpenFileRequest(file.FileName,new ReadOnlyFile(path))))
                    throw new InvalidOperationException("未找到可查看 PDF 的应用。");
                return;
            }
            var page = new ContentPage { Title = file.FileName };
            var close = new Button { Text = "关闭", TextColor = Colors.Black, BackgroundColor = Colors.White };
            close.Clicked += async (_,_) => await parent.Navigation.PopModalAsync();
            View content = file.ContentType.StartsWith("image/",StringComparison.Ordinal)
                ? new Image { Source = ImageSource.FromStream(() => new MemoryStream(file.Content,false)), Aspect = Aspect.AspectFit, BackgroundColor = Colors.White }
                : new ScrollView { Content = new Label { Text = System.Text.Encoding.UTF8.GetString(file.Content),LineBreakMode = LineBreakMode.WordWrap } };
            var grid = new Grid { Padding = 20,RowSpacing = 12,RowDefinitions = [new(GridLength.Auto),new(GridLength.Auto),new(GridLength.Star)] };
            grid.Add(close); grid.Add(new Label { Text = file.FileName },0,1); grid.Add(content,0,2); page.Content = grid;
            await parent.Navigation.PushModalAsync(page);
        }
        catch (Exception ex) { await parent.DisplayAlertAsync("协议留档",ex is HttpRequestException ? "文件加载失败，请检查网络后重试。" : ex.Message,"确定"); }
        finally { button.IsEnabled = true; }
    }
}
