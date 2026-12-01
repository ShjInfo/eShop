using eShop.ClientApp.Services.PersonalLedger;

namespace eShop.ClientApp.Views;

public sealed class LedgerPhotoCropPage : ContentPage
{
    private readonly TaskCompletionSource<byte[]> _completion = new(TaskCreationOptions.RunContinuationsAsynchronously);
    public Task<byte[]> Result => _completion.Task;
    private sealed class Overlay : IDrawable
    {
        public LedgerCrop Selection = new(0, 0, 1, 1);
        public RectF ImageBounds;
        public int ImageWidth, ImageHeight;
        public void Draw(ICanvas canvas, RectF bounds)
        {
            float scale = Math.Min(bounds.Width / ImageWidth, bounds.Height / ImageHeight);
            ImageBounds = new((bounds.Width - ImageWidth * scale) / 2, (bounds.Height - ImageHeight * scale) / 2, ImageWidth * scale, ImageHeight * scale);
            var crop = new RectF(ImageBounds.X + (float)Selection.Left * ImageBounds.Width, ImageBounds.Y + (float)Selection.Top * ImageBounds.Height,
                (float)(Selection.Right - Selection.Left) * ImageBounds.Width, (float)(Selection.Bottom - Selection.Top) * ImageBounds.Height);
            canvas.FillColor = Colors.Black.WithAlpha(.5f);
            canvas.FillRectangle(ImageBounds.X, ImageBounds.Y, ImageBounds.Width, crop.Top - ImageBounds.Top);
            canvas.FillRectangle(ImageBounds.X, crop.Bottom, ImageBounds.Width, ImageBounds.Bottom - crop.Bottom);
            canvas.FillRectangle(ImageBounds.X, crop.Top, crop.Left - ImageBounds.Left, crop.Height);
            canvas.FillRectangle(crop.Right, crop.Top, ImageBounds.Right - crop.Right, crop.Height);
            canvas.StrokeColor = Colors.Lime; canvas.StrokeSize = 2; canvas.DrawRectangle(crop);
        }
        public Point Normalize(PointF point) => new(Math.Clamp((point.X - ImageBounds.X) / Math.Max(1, ImageBounds.Width), 0, 1), Math.Clamp((point.Y - ImageBounds.Y) / Math.Max(1, ImageBounds.Height), 0, 1));
    }

    public LedgerPhotoCropPage(byte[] source)
    {
        Title = "裁剪凭据";
        var size = LedgerPhotoCropper.Size(source);
        var overlay = new Overlay { ImageWidth = size.Width, ImageHeight = size.Height };
        var drawing = new GraphicsView { Drawable = overlay };
        var image = new Image { Source = ImageSource.FromStream(() => new MemoryStream(source, false)), Aspect = Aspect.AspectFit };
        var preview = new Grid { BackgroundColor = Colors.Black, IsClippedToBounds = true, MinimumHeightRequest = 40, Children = { image, drawing } };
        var selection = new Label { FontSize = 12 };
        var quality = new Slider { Minimum = 50, Maximum = 95, Value = 82 };
        var qualityLabel = BusinessPageTypography.Body("照片质量 82% · 最长边 1800 像素");
        quality.ValueChanged += (_, e) => qualityLabel.Text = $"照片质量 {e.NewValue:0}% · 最长边 1800 像素";
        var top = new VerticalStackLayout { Spacing = 8, Children =
        { BusinessPageTypography.Body("在照片上拖动选取凭据范围；可重置为全图。保存的是裁剪压缩后的副本，相册原照片不变。"), selection } };
        Point start = default;
        drawing.StartInteraction += (_, args) => { if (args.Touches.Length > 0) start = overlay.Normalize(args.Touches[0]); };
        void Drag(TouchEventArgs args)
        {
            if (args.Touches.Length == 0) return;
            var end = overlay.Normalize(args.Touches[0]);
            if (Math.Abs(start.X - end.X) < .01 || Math.Abs(start.Y - end.Y) < .01) return;
            overlay.Selection = new(Math.Min(start.X, end.X), Math.Min(start.Y, end.Y), Math.Max(start.X, end.X), Math.Max(start.Y, end.Y));
            selection.Text = $"选取宽度 {(overlay.Selection.Right - overlay.Selection.Left):P0}，高度 {(overlay.Selection.Bottom - overlay.Selection.Top):P0}";
            drawing.Invalidate();
        }
        drawing.DragInteraction += (_, args) => Drag(args);
        drawing.EndInteraction += (_, args) => Drag(args);
        var reset = new Button { Text = "重置全图", FontSize = 14, MinimumHeightRequest = 44,
            BackgroundColor = Color.FromArgb("#EDF4F1"), TextColor = Color.FromArgb("#245B50") };
        reset.Clicked += (_, _) => { overlay.Selection = new(0, 0, 1, 1); selection.Text = "已选择全图"; drawing.Invalidate(); };
        var save = new Button { Text = "使用此裁剪", FontSize = 14, MinimumHeightRequest = 44,
            BackgroundColor = Color.FromArgb("#176C5F"), TextColor = Colors.White };
        var error = BusinessPageTypography.Body("");
        save.Clicked += async (_, _) =>
        {
            save.IsEnabled = false;
            try
            {
                var crop = overlay.Selection; int compression = (int)Math.Round(quality.Value);
                var bytes = await Task.Run(() => LedgerPhotoCropper.Crop(source, crop, quality: compression));
                _completion.TrySetResult(bytes); await Navigation.PopAsync();
            }
            catch (Exception ex) { error.Text = ex is FormatException ? ex.Message : "照片处理失败，请重新选择。"; }
            finally { save.IsEnabled = true; }
        };
        var bottom = new VerticalStackLayout { Spacing = 6, Children = { qualityLabel, quality, error, new HorizontalStackLayout { Spacing = 8, Children = { reset, save } } } };
        var layout = new Grid { Padding = 12, RowSpacing = 10, RowDefinitions =
        { new RowDefinition(GridLength.Auto), new RowDefinition(GridLength.Star), new RowDefinition(GridLength.Auto) } };
        layout.Add(top); layout.Add(preview, 0, 1); layout.Add(bottom, 0, 2); Content = layout;
    }
    protected override void OnDisappearing() { _completion.TrySetResult(null); base.OnDisappearing(); }
}
