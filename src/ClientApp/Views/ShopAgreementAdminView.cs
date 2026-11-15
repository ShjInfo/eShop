using eShop.ClientApp.Models.Shops;
using eShop.ClientApp.Services.Shops;

namespace eShop.ClientApp.Views;

public sealed class ShopAgreementAdminView : ContentPage
{
    public ShopAgreementAdminView(IShopApplicationService service)
    {
        Title = "平台开店协议";
        var message = new Label { Text = "初始文件为待正式发布的模板。上传 PDF 后，新的申请会显示新版本；历史申请保留原协议版本。", LineBreakMode = LineBreakMode.WordWrap };
        var view = new Button { Text = "查看当前协议" };
        var download = new Button { Text = "下载当前协议" };
        var upload = new Button { Text = "选择并上传新版 PDF（最大 4 MB）" };
        async Task OpenAsync(bool save)
        {
            try { await Launcher.Default.OpenAsync(service.PublicUrl("api/shop-agreement?download=" + save.ToString().ToLowerInvariant())); }
            catch (Exception) { message.Text = "协议链接打开失败，请检查网络。"; }
        }
        view.Clicked += async (_,_) => await OpenAsync(false);
        download.Clicked += async (_,_) => await OpenAsync(true);
        upload.Clicked += async (_,_) =>
        {
            try
            {
                var file = await FilePicker.Default.PickAsync(new PickOptions { PickerTitle = "选择正式开店协议 PDF" });
                if (file is null) return;
                upload.IsEnabled = false;
                await using var source = await file.OpenReadAsync();
                using var bytes = new MemoryStream();
                var buffer = new byte[8192];
                int count;
                while ((count = await source.ReadAsync(buffer)) > 0)
                {
                    if (bytes.Length + count > 4194304) throw new InvalidOperationException("PDF 文件不能超过 4 MB。");
                    bytes.Write(buffer,0,count);
                }
                var version = await service.UploadAgreementAsync(new UploadShopAgreementRequest(file.FileName,bytes.ToArray()),CancellationToken.None);
                message.Text = $"上传成功：{file.FileName}\n版本：{version}\n新申请将使用此版本。";
            }
            catch (Exception ex) { message.Text = ex is HttpRequestException ? "上传结果未确认，请先查看当前协议确认是否已更新。" : ex.Message; }
            finally { upload.IsEnabled = true; }
        };
        Content = new ScrollView { Content = new VerticalStackLayout { Padding = 20, Spacing = 16, MaximumWidthRequest = 760, Children = { message,view,download,upload } } };
        AdminNavigationHost.WrapChild(this, "agreement");
    }
}
