using CommunityToolkit.Maui.Views;

namespace eShop.ClientApp.Views;

public sealed class ShopAgreementSignatureView : ContentPage
{
    public ShopAgreementSignatureView(Action<byte[]> save)
    {
        Title = "手写签署协议";
        var drawing = new DrawingView { IsMultiLineModeEnabled = true, ShouldClearOnFinish = false, LineColor = Colors.Black, LineWidth = 3, BackgroundColor = Colors.White };
        var cancel = new Button { Text = "取消", TextColor = Colors.Black, BackgroundColor = Colors.White };
        var clear = new Button { Text = "清空重写", TextColor = Colors.Black, BackgroundColor = Colors.White };
        var confirm = new Button { Text = "保存签名", TextColor = Colors.White, BackgroundColor = Color.FromArgb("#00857D") };
        cancel.Clicked += async (_,_) => await Navigation.PopModalAsync();
        clear.Clicked += (_,_) => drawing.Clear();
        confirm.Clicked += async (_,_) =>
        {
            try
            {
                if (drawing.Lines.Count == 0) { await DisplayAlertAsync("签名","请先在白色区域手写签名。","确定"); return; }
                confirm.IsEnabled = false;
                using var stream = await drawing.GetImageStream(1024,400,CancellationToken.None);
                using var bytes = new MemoryStream(); await stream.CopyToAsync(bytes);
                if (bytes.Length is 0 or > 524288) throw new InvalidOperationException("签名图像无效或超过 512 KB，请清空后重写。");
                save(bytes.ToArray());
                await Navigation.PopModalAsync();
            }
            catch (Exception ex) { await DisplayAlertAsync("签名",ex.Message,"确定"); }
            finally { confirm.IsEnabled = true; }
        };
        var actions = new Grid { ColumnDefinitions = [new(GridLength.Star),new(GridLength.Star),new(GridLength.Star)], ColumnSpacing = 12 };
        actions.Add(cancel); actions.Add(clear,1,0); actions.Add(confirm,2,0);
        var grid = new Grid { Padding = 20, RowSpacing = 12, RowDefinitions = [new(GridLength.Auto),new(GridLength.Star),new(GridLength.Auto)], MaximumWidthRequest = 900 };
        grid.Add(new Label { Text = "请使用鼠标、触控笔或手指签名。保存后返回申请页，可先保存草稿；确认阅读并提交申请后正式留档。", LineBreakMode = LineBreakMode.WordWrap });
        grid.Add(new Border { Content = drawing, Stroke = Colors.Gray, StrokeThickness = 1 },0,1);
        grid.Add(actions,0,2); Content = grid;
    }
}
