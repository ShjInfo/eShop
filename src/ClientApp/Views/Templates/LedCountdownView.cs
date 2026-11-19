namespace eShop.ClientApp.Views.Templates;

// Seven-segment display drawn with MAUI graphics, consistent across desktop and Android.
public sealed class LedCountdownView : GraphicsView, IDrawable
{
    public static readonly BindableProperty TextProperty = BindableProperty.Create(nameof(Text), typeof(string),
        typeof(LedCountdownView), "00:00:00", propertyChanged: (view, _, _) => ((LedCountdownView)view).Invalidate());
    public string Text { get => (string)GetValue(TextProperty); set => SetValue(TextProperty, value); }

    private static readonly int[] Digits = [0x3F, 0x06, 0x5B, 0x4F, 0x66, 0x6D, 0x7D, 0x07, 0x7F, 0x6F];
    private static readonly RectF[] Segments =
    [new(1, 0, 6, 1.5f), new(6.5f, 1, 1.5f, 6), new(6.5f, 8, 1.5f, 6),
     new(1, 14, 6, 1.5f), new(0, 8, 1.5f, 6), new(0, 1, 1.5f, 6), new(1, 7, 6, 1.5f)];

    public LedCountdownView() => Drawable = this;

    public void Draw(ICanvas canvas, RectF dirtyRect)
    {
        canvas.FillColor = Color.FromArgb("#10241B");
        canvas.FillRoundedRectangle(dirtyRect, 3);
        var width = Text.Sum(character => character == ':' ? 4 : 10);
        var scale = Math.Min((dirtyRect.Width - 8) / Math.Max(1, width), (dirtyRect.Height - 4) / 16);
        canvas.SaveState();
        canvas.Translate((dirtyRect.Width - width * scale) / 2, (dirtyRect.Height - 16 * scale) / 2);
        canvas.Scale(scale, scale);
        foreach (var character in Text)
        {
            if (character == ':')
            {
                canvas.FillColor = Color.FromArgb("#65FFA5");
                canvas.FillCircle(1, 5, 0.9f);
                canvas.FillCircle(1, 11, 0.9f);
                canvas.Translate(4, 0);
                continue;
            }
            var mask = character is >= '0' and <= '9' ? Digits[character - '0'] : 0;
            for (var i = 0; i < Segments.Length; i++)
            {
                var segment = Segments[i];
                var lit = (mask & (1 << i)) != 0;
                if (lit)
                {
                    canvas.FillColor = Color.FromArgb("#267E4A");
                    canvas.FillRoundedRectangle(segment.X - 0.45f, segment.Y - 0.45f,
                        segment.Width + 0.9f, segment.Height + 0.9f, 0.8f);
                }
                canvas.FillColor = Color.FromArgb(lit ? "#79FFAD" : "#203D2D");
                canvas.FillRoundedRectangle(segment, 0.5f);
            }
            canvas.Translate(10, 0);
        }
        canvas.RestoreState();
    }
}
