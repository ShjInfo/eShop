using eShop.ClientApp.Services.PersonalLedger;

namespace eShop.ClientApp.Views;

internal sealed class LedgerChartView : GraphicsView, IDrawable
{
    private LedgerChartPage _data;
    private int _kind;
    private bool _incomePie;
    private int _metric;
    private RectF _bounds;
    internal event Action<LedgerChartPoint> Selected;
    internal static readonly Color IncomeColor = Color.FromArgb("#176C5F"), ExpenseColor = Color.FromArgb("#B86D37");
    internal static readonly Color[] PieColors = [IncomeColor, ExpenseColor, Color.FromArgb("#467AB8"), Color.FromArgb("#936BA6"), Color.FromArgb("#839D3E"), Color.FromArgb("#B55170"), Color.FromArgb("#5A9E9E"), Color.FromArgb("#8B8276")];
    internal LedgerChartView()
    {
        Drawable = this; HeightRequest = 260; BackgroundColor = Colors.White;
        StartInteraction += (_, args) =>
        {
            if (_data?.Points.Length is not > 0 || args.Touches.Length == 0) return;
            var p = args.Touches[0]; int index;
            if (_kind == 2)
            {
                float cx = _bounds.Center.X, cy = _bounds.Center.Y, radius = Math.Min(_bounds.Width, _bounds.Height) * .4f;
                if (Math.Pow(p.X - cx, 2) + Math.Pow(p.Y - cy, 2) > radius * radius) return;
                double angle = (Math.Atan2(p.Y - cy, p.X - cx) + Math.PI * 2.5) % (Math.PI * 2);
                double total = _data.Points.Sum(x => (double)(_incomePie ? x.Income : x.Expense)), cumulative = 0; index = _data.Points.Length - 1;
                for (int i = 0; i < _data.Points.Length; i++) { cumulative += (double)(_incomePie ? _data.Points[i].Income : _data.Points[i].Expense) / total * Math.PI * 2; if (angle <= cumulative) { index = i; break; } }
            }
            else index = Math.Clamp((int)((p.X - 48) / Math.Max(1, _bounds.Width - 60) * _data.Points.Length), 0, _data.Points.Length - 1);
            Selected?.Invoke(_data.Points[index]);
        };
    }
    internal void Show(LedgerChartPage data, int kind = 0, int metric = 0)
    {
        _data = data; _kind = kind; _metric = metric; _incomePie = metric == 2;
        SemanticProperties.SetDescription(this, data is null ? "暂无图表" : $"{data.Currency} 统计图，详细数值可在下方明细查看。"); Invalidate();
    }
    public void Draw(ICanvas canvas, RectF bounds)
    {
        _bounds = bounds; canvas.FontSize = 11; canvas.FontColor = Color.FromArgb("#596C63");
        if (_data?.Points.Length is not > 0)
        {
            canvas.DrawString(_data?.Message ?? "暂无图表数据", bounds.X + 12, bounds.Y + 12, bounds.Width - 24, bounds.Height - 24, HorizontalAlignment.Center, VerticalAlignment.Center); return;
        }
        if (_kind == 2) { DrawPie(canvas, bounds); return; }
        float left = 48, top = 14, width = Math.Max(1, bounds.Width - 60), height = Math.Max(1, bounds.Height - 58);
        var values = _data.Points.SelectMany(x => _metric switch { 1 => new[] { (double)x.Expense }, 2 => new[] { (double)x.Income }, _ => new[] { (double)x.Income, (double)x.Expense } }).ToArray();
        double min = Math.Min(0, values.Min()), max = Math.Max(0, values.Max());
        if (max == min) max = min + 1;
        float Y(double value) => top + height * (float)((max - value) / (max - min));
        for (int i = 0; i <= 4; i++)
        {
            double value = min + (max - min) * i / 4; float y = Y(value);
            canvas.StrokeColor = Color.FromArgb("#E1EAE5"); canvas.StrokeSize = 1; canvas.DrawLine(left, y, left + width, y);
            string text = Math.Abs(value) >= 1e12 ? value.ToString("0.#E+0") : Math.Abs(value) >= 10000 ? (value / 10000).ToString("0.#") + "万" : value.ToString("0.##");
            canvas.DrawString(text, 0, y - 8, left - 5, 16, HorizontalAlignment.Right, VerticalAlignment.Center);
        }
        float cell = width / _data.Points.Length, zero = Y(0);
        canvas.StrokeColor = Color.FromArgb("#81958A"); canvas.DrawLine(left, zero, left + width, zero);
        for (int series = 0; series < 2; series++)
        {
            if (_metric == 1 && series == 0 || _metric == 2 && series == 1) continue;
            var color = series == 0 ? IncomeColor : ExpenseColor; canvas.FillColor = color; canvas.StrokeColor = color; canvas.StrokeSize = 2;
            using var line = new PathF();
            for (int i = 0; i < _data.Points.Length; i++)
            {
                float x = left + cell * (i + .5f), y = Y((double)(series == 0 ? _data.Points[i].Income : _data.Points[i].Expense));
                if (_kind == 0) canvas.FillRectangle(x + (_metric != 0 ? -cell * .28f : series == 0 ? -cell * .32f : cell * .04f), Math.Min(zero, y), cell * (_metric == 0 ? .28f : .56f), Math.Abs(zero - y));
                else { if (i == 0) line.MoveTo(x, y); else line.LineTo(x, y); canvas.FillCircle(x, y, 3); }
            }
            if (_kind == 1) canvas.DrawPath(line);
        }
        int step = Math.Max(1, (int)Math.Ceiling(_data.Points.Length / 5d));
        for (int i = 0; i < _data.Points.Length; i += step)
        {
            string text = _data.Points[i].Label;
            if (text.Length == 10 && text[4] == '-') text = text[5..]; else if (text.Contains("-W")) text = text[(text.IndexOf("-W", StringComparison.Ordinal) + 1)..];
            if (text.Length > 7) text = text[..6] + "…";
            canvas.DrawString(text, left + cell * i, top + height + 8, cell * step - 2, 28, HorizontalAlignment.Center, VerticalAlignment.Top);
        }
    }
    private void DrawPie(ICanvas canvas, RectF bounds)
    {
        double total = _data.Points.Sum(x => (double)(_incomePie ? x.Income : x.Expense));
        if (total <= 0) return;
        float cx = bounds.Center.X, cy = bounds.Center.Y, radius = Math.Min(bounds.Width, bounds.Height) * .4f; double start = -Math.PI / 2;
        for (int i = 0; i < _data.Points.Length; i++)
        {
            double angle = (double)(_incomePie ? _data.Points[i].Income : _data.Points[i].Expense) / total * Math.PI * 2;
            using var path = new PathF(); path.MoveTo(cx, cy); int steps = Math.Max(2, (int)Math.Ceiling(angle * 14));
            for (int n = 0; n <= steps; n++) { double a = start + angle * n / steps; path.LineTo(cx + (float)Math.Cos(a) * radius, cy + (float)Math.Sin(a) * radius); }
            path.Close(); canvas.FillColor = PieColors[i % PieColors.Length]; canvas.FillPath(path); start += angle;
        }
    }
}
