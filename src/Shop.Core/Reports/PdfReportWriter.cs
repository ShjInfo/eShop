using System.Globalization;
using System.Text;
using PdfSharp;
using PdfSharp.Drawing;
using PdfSharp.Fonts;
using PdfSharp.Pdf;

namespace eShop.Shop.API;

internal static partial class PdfReportWriter
{
    private const string FontFamily = "Noto Sans SC";
    private const string FontResource = "Shop.Reports.Fonts.NotoSansSC-Regular.ttf";
    private const string MoneyFormat = "#,##0.0000";

    static PdfReportWriter()
    {
        // The four hosts link this writer. Reuse the process-wide resolver if multiple host assemblies run together.
        lock (typeof(GlobalFontSettings))
            GlobalFontSettings.FontResolver ??= new ReportFontResolver();
    }

    internal static void Write(Stream destination, ReportDocument report, string shopName, CancellationToken ct, string? claimCode = null,
        string scopeLabel = "店铺", double[]? columnWeights = null, string[]? notes = null, string amountFormat = MoneyFormat)
    {
        ct.ThrowIfCancellationRequested();
        using var pdf = new PdfDocument();
        pdf.Info.Title = report.Title;
        pdf.Info.Creator = "eShop";
        using (var layout = new ReportLayout(pdf, report, shopName, scopeLabel: scopeLabel, columnWeights: columnWeights, amountFormat: amountFormat))
        {
            layout.StartPage();
            var index = 0;
            foreach (var row in report.Rows)
            {
                ct.ThrowIfCancellationRequested();
                layout.WriteRow(row, index++);
            }
            if (index == 0)
                layout.WriteEmpty();
            layout.WriteTotals();
            if (notes is { Length: > 0 }) layout.WriteNotes(notes);
            if (claimCode is not null) layout.WriteClaim(claimCode);
            layout.FinishPages(ct);
        }
        ct.ThrowIfCancellationRequested();
        pdf.Save(destination, closeStream: false);
    }

    private sealed class ReportFontResolver : IFontResolver
    {
        private readonly Lazy<byte[]> _font = new(() =>
        {
            using var resource = typeof(PdfReportWriter).Assembly.GetManifestResourceStream(FontResource)
                ?? throw new InvalidDataException("The embedded report font is missing.");
            using var buffer = new MemoryStream();
            resource.CopyTo(buffer);
            return buffer.ToArray();
        });

        public FontResolverInfo? ResolveTypeface(string familyName, bool bold, bool italic) =>
            familyName == FontFamily ? new FontResolverInfo(FontFamily) : null;

        public byte[]? GetFont(string faceName) => faceName == FontFamily ? _font.Value : null;
    }

    private sealed class ReportLayout(PdfDocument pdf, ReportDocument report, string shopName, string[]? voucherHeader = null,
        string scopeLabel = "店铺", double[]? columnWeights = null, string amountFormat = MoneyFormat) : IDisposable
    {
        private const double Margin = 36;
        private const double CellPadding = 6;
        private const double LineHeight = 14;
        private const double CellInset = 3;
        private const double RowHeight = LineHeight + 2 * CellInset;
        private const double FooterSpace = 49;
        private static readonly XSolidBrush Ink = new(XColor.FromArgb(27, 43, 58));
        private static readonly XSolidBrush Muted = new(XColor.FromArgb(75, 92, 109));
        private static readonly XSolidBrush Navy = new(XColor.FromArgb(28, 63, 89));
        private static readonly XSolidBrush Stripe = new(XColor.FromArgb(245, 248, 251));
        private static readonly XSolidBrush SummaryFill = new(XColor.FromArgb(234, 241, 247));
        private static readonly XPen Rule = new(XColor.FromArgb(218, 227, 234), 0.5);
        private readonly XFont _body = new(FontFamily, 9);
        private readonly XFont _title = new(FontFamily, 21);
        private readonly Dictionary<string, double> _glyphWidths = new(StringComparer.Ordinal);
        private XGraphics _graphics = null!;
        private double[] _widths = [];
        private double _pageWidth, _pageHeight, _contentWidth, _y;
        private double TotalsHeight => 12 + (report.Totals.Length + 1) * RowHeight;

        internal void StartPage()
        {
            _graphics?.Dispose();
            var page = pdf.AddPage();
            page.Size = PageSize.A4;
            page.Orientation = report.Columns.Length >= 7 ? PageOrientation.Landscape : PageOrientation.Portrait;
            _pageWidth = page.Width.Point;
            _pageHeight = page.Height.Point;
            _contentWidth = _pageWidth - 2 * Margin;
            _widths = voucherHeader is not null
                ? [_contentWidth * 0.39, _contentWidth * 0.25, _contentWidth * 0.18, _contentWidth * 0.18]
                : ColumnWidths(report.Columns.Length, _contentWidth, columnWeights);
            _graphics = XGraphics.FromPdfPage(page);
            _graphics.DrawString(report.Title, _title, Navy, new XRect(Margin, 33, _contentWidth, 31), XStringFormats.CenterLeft);
            var period = report.Period.Replace("_", " 至 ", StringComparison.Ordinal);
            if (voucherHeader is null)
                DrawLine($"期间：{period}", Muted, Margin, 68, _contentWidth);
            var clockLabel = voucherHeader is null ? "制表时间" : "生成时间";
            DrawLine(FormattableString.Invariant($"{clockLabel}（UTC）：{report.GeneratedAt:yyyy-MM-dd HH:mm:ss}"),
                Muted, Margin, 68, _contentWidth, right: true);
            _y = 87;
            var name = string.Join(' ', shopName.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
            foreach (var line in Wrap(scopeLabel + "：" + name, _contentWidth))
            {
                DrawLine(line, Muted, Margin, _y, _contentWidth);
                _y += LineHeight;
            }
            if (voucherHeader is not null)
                foreach (var value in voucherHeader)
                    foreach (var line in Wrap(value, _contentWidth))
                    {
                        DrawLine(line, Ink, Margin, _y, _contentWidth);
                        _y += LineHeight;
                    }

            _y += 9;
            _graphics.DrawRectangle(Navy, Margin, _y, _contentWidth, 24);
            var x = Margin;
            for (var i = 0; i < report.Columns.Length; i++)
            {
                DrawLine(report.Columns[i], XBrushes.White, x + CellPadding, _y + 5, _widths[i] - 2 * CellPadding,
                    IsAmountColumn(i));
                x += _widths[i];
            }
            _y += 24;
        }

        internal void WriteRow(object?[] values, int index)
        {
            var cells = new string[values.Length][];
            var lineCount = 1;
            for (var i = 0; i < values.Length; i++)
            {
                cells[i] = values[i] switch
                {
                    decimal amount => [amount.ToString(amountFormat, CultureInfo.InvariantCulture)],
                    string text => Wrap(text, _widths[i] - 2 * CellPadding),
                    _ => [""]
                };
                lineCount = Math.Max(lineCount, cells[i].Length);
            }

            // Keep the last data row with its totals when the current page has insufficient space.
            var reserve = index == report.RowCount - 1 && report.Totals.Length > 0 ? TotalsHeight : 0;
            if (_y + lineCount * LineHeight + 2 * CellInset + reserve > _pageHeight - FooterSpace)
                StartPage();

            for (var offset = 0; offset < lineCount;)
            {
                var fit = (int)((_pageHeight - FooterSpace - _y - 2 * CellInset) / LineHeight);
                var count = Math.Min(lineCount - offset, fit);
                if (count < 1)
                    throw new InvalidDataException("The report header leaves no room for the table.");
                var height = count * LineHeight + 2 * CellInset;
                if (index % 2 == 0)
                    _graphics.DrawRectangle(Stripe, Margin, _y, _contentWidth, height);

                var x = Margin;
                for (var column = 0; column < values.Length; column++)
                {
                    for (var line = offset; line < Math.Min(offset + count, cells[column].Length); line++)
                        DrawLine(cells[column][line], Ink, x + CellPadding, _y + CellInset + (line - offset) * LineHeight,
                            _widths[column] - 2 * CellPadding, values[column] is decimal);
                    x += _widths[column];
                }
                EndRow(height);
                offset += count;
                if (offset < lineCount)
                    StartPage();
            }
        }

        internal void WriteEmpty()
        {
            DrawLine("所选条件无明细记录。", Muted, Margin + CellPadding, _y + CellInset, _contentWidth - 2 * CellPadding);
            EndRow(RowHeight);
        }

        internal void WriteNotes(IEnumerable<string> notes)
        {
            _y += 9;
            foreach (var note in notes.Prepend("附注"))
            {
                foreach (var line in Wrap(note, _contentWidth - 2 * CellPadding))
                {
                    if (_y + LineHeight > _pageHeight - FooterSpace) StartPage();
                    DrawLine(line, Muted, Margin + CellPadding, _y, _contentWidth - 2 * CellPadding);
                    _y += LineHeight;
                }
            }
        }

        internal void WriteTotals()
        {
            if (report.Totals.Length == 0)
                return;
            if (_y + TotalsHeight > _pageHeight - FooterSpace)
                StartPage();
            _y += 12;
            _graphics.DrawRectangle(Navy, Margin, _y, _contentWidth, RowHeight);
            DrawLine(voucherHeader is null ? "报表汇总" : "凭证合计", XBrushes.White,
                Margin + CellPadding, _y + CellInset, _contentWidth - 2 * CellPadding);
            DrawLine("金额", XBrushes.White, Margin + CellPadding, _y + CellInset, _contentWidth - 2 * CellPadding, right: true);
            _y += RowHeight;
            foreach (var total in report.Totals)
            {
                _graphics.DrawRectangle(SummaryFill, Margin, _y, _contentWidth, RowHeight);
                DrawLine(total.Label, Ink, Margin + CellPadding, _y + CellInset, _contentWidth - 2 * CellPadding);
                DrawLine(total.Amount.ToString(amountFormat, CultureInfo.InvariantCulture), Ink,
                    Margin + _contentWidth - 170, _y + CellInset, 170 - CellPadding, right: true);
                EndRow(RowHeight);
            }
        }

        internal void WriteClaim(string code)
        {
            const double imageSize = 96;
            if (_y + imageSize + 48 > _pageHeight - FooterSpace)
                StartPage();
            DrawLine("顾客可在「我的订单」扫描小票二维码认领", Ink, Margin, _y + 12, _contentWidth);
            DrawLine(code, Ink, Margin, _y + 26, _contentWidth);
            using var matrix = QRCoder.QRCodeGenerator.GenerateQrCode(code, QRCoder.QRCodeGenerator.ECCLevel.M);
            var module = imageSize / matrix.ModuleMatrix.Count;
            _graphics.DrawRectangle(XBrushes.White, Margin, _y + 42, imageSize, imageSize);
            for (var row = 0; row < matrix.ModuleMatrix.Count; row++)
            {
                var pixels = matrix.ModuleMatrix[row];
                for (var column = 0; column < pixels.Length; column++)
                    if (pixels[column])
                        _graphics.DrawRectangle(XBrushes.Black, Margin + column * module, _y + 42 + row * module, module, module);
            }
            _y += imageSize + 48;
        }

        internal void WriteVoucherNotes(string value)
        {
            foreach (var line in Wrap(value, _contentWidth))
            {
                if (_y + LineHeight + 3 > _pageHeight - FooterSpace)
                    StartPage();
                DrawLine(line, Ink, Margin, _y + 3, _contentWidth);
                _y += LineHeight;
            }
        }

        internal void FinishPages(CancellationToken ct)
        {
            _graphics.Dispose();
            _graphics = null!;
            for (var index = 0; index < pdf.PageCount; index++)
            {
                ct.ThrowIfCancellationRequested();
                using var graphics = XGraphics.FromPdfPage(pdf.Pages[index], XGraphicsPdfPageOptions.Append);
                graphics.DrawLine(Rule, Margin, _pageHeight - 38, _pageWidth - Margin, _pageHeight - 38);
                graphics.DrawString(FormattableString.Invariant($"第 {index + 1} / {pdf.PageCount} 页"),
                    _body, Muted, new XRect(Margin, _pageHeight - 33, _contentWidth, LineHeight), XStringFormats.Center);
            }
        }

        private void EndRow(double height)
        {
            _y += height;
            _graphics.DrawLine(Rule, Margin, _y, _pageWidth - Margin, _y);
        }

        private void DrawLine(string text, XBrush brush, double x, double y, double width, bool right = false)
        {
            if (text.Length == 0)
                return;
            var font = _body;
            if (right)
            {
                var measured = _graphics.MeasureString(text, font).Width;
                if (measured > width)
                    font = new XFont(FontFamily, font.Size * width / measured);
            }
            _graphics.DrawString(text, font, brush, new XRect(x, y, width, LineHeight),
                right ? XStringFormats.CenterRight : XStringFormats.CenterLeft);
        }

        private string[] Wrap(string text, double width)
        {
            var result = new List<string>();
            foreach (var paragraph in text.Replace("\r\n", "\n").Replace('\r', '\n').Split('\n'))
            {
                var line = new StringBuilder();
                var measured = 0.0;
                var elements = StringInfo.GetTextElementEnumerator(paragraph.Replace('\t', ' '));
                while (elements.MoveNext())
                {
                    var glyph = elements.GetTextElement();
                    if (!_glyphWidths.TryGetValue(glyph, out var advance))
                    {
                        advance = _graphics.MeasureString(glyph, _body).Width;
                        if (_glyphWidths.Count < 4096)
                            _glyphWidths.Add(glyph, advance);
                    }
                    if (line.Length > 0 && measured + advance > width)
                    {
                        result.Add(line.ToString());
                        line.Clear();
                        measured = 0;
                    }
                    line.Append(glyph);
                    measured += advance;
                }
                result.Add(line.ToString());
            }
            return result.ToArray();
        }

        private bool IsAmountColumn(int index) => index >= (voucherHeader is not null ? 2 : report.Columns.Length == 8 ? 5 : 3);

        private static double[] ColumnWidths(int columns, double contentWidth, double[]? weights)
        {
            double[] widths = weights ?? columns switch
            {
                9 => [62, 61, 113, 89, 89, 89, 89, 89, 89],
                8 => [67, 103, 62, 123, 145, 90, 90, 90],
                7 => [70, 150, 125, 90, 100, 88, 88],
                6 => [67, 104, 94, 96, 109, 73],
                5 => [80, 103, 140, 100, 100],
                _ => [80, 95, 230, 118]
            };
            var scale = contentWidth / widths.Sum();
            return widths.Select(width => width * scale).ToArray();
        }

        public void Dispose() => _graphics?.Dispose();
    }
}
