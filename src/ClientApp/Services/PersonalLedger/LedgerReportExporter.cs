using System.Globalization;
using System.IO.Compression;
using System.Text;
using System.Xml;
using SkiaSharp;

namespace eShop.ClientApp.Services.PersonalLedger;

public static class LedgerReportExporter
{
    private const string Ns = "http://schemas.openxmlformats.org/spreadsheetml/2006/main";
    public static void Excel(Stream output, LedgerReport report, CancellationToken ct = default)
    {
        using var zip = new ZipArchive(output, ZipArchiveMode.Create, true);
        void Part(string name, string xml) { using var writer = new StreamWriter(zip.CreateEntry(name).Open(), new UTF8Encoding(false)); writer.Write(xml); }
        Part("[Content_Types].xml", """
            <?xml version="1.0" encoding="utf-8"?><Types xmlns="http://schemas.openxmlformats.org/package/2006/content-types"><Default Extension="rels" ContentType="application/vnd.openxmlformats-package.relationships+xml"/><Default Extension="xml" ContentType="application/xml"/><Override PartName="/xl/workbook.xml" ContentType="application/vnd.openxmlformats-officedocument.spreadsheetml.sheet.main+xml"/><Override PartName="/xl/styles.xml" ContentType="application/vnd.openxmlformats-officedocument.spreadsheetml.styles+xml"/><Override PartName="/xl/worksheets/sheet1.xml" ContentType="application/vnd.openxmlformats-officedocument.spreadsheetml.worksheet+xml"/><Override PartName="/xl/worksheets/sheet2.xml" ContentType="application/vnd.openxmlformats-officedocument.spreadsheetml.worksheet+xml"/><Override PartName="/xl/worksheets/sheet3.xml" ContentType="application/vnd.openxmlformats-officedocument.spreadsheetml.worksheet+xml"/></Types>
            """);
        Part("_rels/.rels", """<?xml version="1.0" encoding="utf-8"?><Relationships xmlns="http://schemas.openxmlformats.org/package/2006/relationships"><Relationship Id="rId1" Type="http://schemas.openxmlformats.org/officeDocument/2006/relationships/officeDocument" Target="xl/workbook.xml"/></Relationships>""");
        Part("xl/workbook.xml", """<?xml version="1.0" encoding="utf-8"?><workbook xmlns="http://schemas.openxmlformats.org/spreadsheetml/2006/main" xmlns:r="http://schemas.openxmlformats.org/officeDocument/2006/relationships"><sheets><sheet name="按时间统计" sheetId="1" r:id="rId1"/><sheet name="按分类统计" sheetId="2" r:id="rId2"/><sheet name="流水明细" sheetId="3" r:id="rId3"/></sheets></workbook>""");
        Part("xl/_rels/workbook.xml.rels", """<?xml version="1.0" encoding="utf-8"?><Relationships xmlns="http://schemas.openxmlformats.org/package/2006/relationships"><Relationship Id="rId1" Type="http://schemas.openxmlformats.org/officeDocument/2006/relationships/worksheet" Target="worksheets/sheet1.xml"/><Relationship Id="rId2" Type="http://schemas.openxmlformats.org/officeDocument/2006/relationships/worksheet" Target="worksheets/sheet2.xml"/><Relationship Id="rId3" Type="http://schemas.openxmlformats.org/officeDocument/2006/relationships/worksheet" Target="worksheets/sheet3.xml"/><Relationship Id="rId4" Type="http://schemas.openxmlformats.org/officeDocument/2006/relationships/styles" Target="styles.xml"/></Relationships>""");
        Part("xl/styles.xml", """<?xml version="1.0" encoding="utf-8"?><styleSheet xmlns="http://schemas.openxmlformats.org/spreadsheetml/2006/main"><fonts count="3"><font><sz val="11"/><name val="Calibri"/></font><font><b/><sz val="11"/><name val="Calibri"/></font><font><b/><sz val="16"/><name val="Calibri"/></font></fonts><fills count="3"><fill><patternFill patternType="none"/></fill><fill><patternFill patternType="gray125"/></fill><fill><patternFill patternType="solid"><fgColor rgb="FFE7F2EE"/><bgColor indexed="64"/></patternFill></fill></fills><borders count="1"><border/></borders><cellStyleXfs count="1"><xf numFmtId="0" fontId="0" fillId="0" borderId="0"/></cellStyleXfs><cellXfs count="5"><xf numFmtId="0" fontId="0" fillId="0" borderId="0" xfId="0"/><xf numFmtId="4" fontId="0" fillId="0" borderId="0" xfId="0" applyNumberFormat="1"/><xf numFmtId="0" fontId="1" fillId="2" borderId="0" xfId="0" applyFill="1"/><xf numFmtId="0" fontId="2" fillId="0" borderId="0" xfId="0"/><xf numFmtId="0" fontId="0" fillId="0" borderId="0" xfId="0" applyAlignment="1"><alignment vertical="top" wrapText="1"/></xf></cellXfs><cellStyles count="1"><cellStyle name="Normal" xfId="0" builtinId="0"/></cellStyles></styleSheet>""");
        static object[] Stats(LedgerStatistic row) => [row.Label, row.Currency, row.Count, row.Income, row.Expense, row.Net, row.Neutral, row.Refund];
        string caption = $"{report.From:yyyy-MM-dd} 至 {report.To:yyyy-MM-dd} · 退款按发生日抵减原分类支出 · 不同币种分别汇总";
        WriteSheet(1, "小账本 · 按时间统计", ["期间", "币种", "笔数", "收入", "净支出", "差额", "不计收支", "已抵减退款"], report.ByTime.Concat(report.Totals).Select(Stats));
        WriteSheet(2, "小账本 · 按分类统计", ["分类", "币种", "笔数", "收入", "净支出", "差额", "不计收支", "已抵减退款"], report.ByCategory.Concat(report.Totals).Select(Stats));
        WriteSheet(3, "小账本 · 流水明细", ["发生时间", "收支", "币种", "金额", "分类", "交易对方", "备注", "来源", "来源单号", "凭据张数", "流水ID", "退款原流水ID"],
            report.Entries.Select(x => new object[] { x.OccurredAt.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture), x.Direction, x.Currency, x.Amount, x.Category, x.Counterparty, x.Note, x.Source, x.Reference, x.Attachments.Length, x.Id, x.RefundOf }));

        void WriteSheet(int index, string title, string[] headers, IEnumerable<object[]> rows)
        {
            using var stream = zip.CreateEntry($"xl/worksheets/sheet{index}.xml").Open();
            using var writer = XmlWriter.Create(stream, new XmlWriterSettings { Encoding = new UTF8Encoding(false), CloseOutput = false });
            writer.WriteStartDocument(); writer.WriteStartElement("worksheet", Ns);
            writer.WriteStartElement("sheetViews", Ns); writer.WriteStartElement("sheetView", Ns); writer.WriteAttributeString("workbookViewId", "0");
            writer.WriteStartElement("pane", Ns); writer.WriteAttributeString("ySplit", "3"); writer.WriteAttributeString("topLeftCell", "A4"); writer.WriteAttributeString("activePane", "bottomLeft"); writer.WriteAttributeString("state", "frozen"); writer.WriteEndElement(); writer.WriteEndElement(); writer.WriteEndElement();
            writer.WriteStartElement("cols", Ns);
            for (int column = 1; column <= headers.Length; column++)
            { writer.WriteStartElement("col", Ns); writer.WriteAttributeString("min", column.ToString()); writer.WriteAttributeString("max", column.ToString()); writer.WriteAttributeString("width", column == 1 ? "24" : column == 7 && index == 3 ? "45" : "18"); writer.WriteAttributeString("customWidth", "1"); writer.WriteEndElement(); }
            writer.WriteEndElement(); writer.WriteStartElement("sheetData", Ns);
            int rowIndex = 0;
            Row([title], 3); Row([caption], 0); Row(headers.Cast<object>().ToArray(), 2);
            foreach (var row in rows) { ct.ThrowIfCancellationRequested(); Row(row, -1); }
            writer.WriteEndElement();
            writer.WriteStartElement("autoFilter", Ns); writer.WriteAttributeString("ref", $"A3:{(char)('A' + headers.Length - 1)}{Math.Max(3, rowIndex)}"); writer.WriteEndElement();
            writer.WriteStartElement("mergeCells", Ns); writer.WriteAttributeString("count", "2");
            foreach (int row in new[] { 1, 2 }) { writer.WriteStartElement("mergeCell", Ns); writer.WriteAttributeString("ref", $"A{row}:{(char)('A' + headers.Length - 1)}{row}"); writer.WriteEndElement(); }
            writer.WriteEndElement(); writer.WriteEndElement(); writer.WriteEndDocument();
            void Row(object[] cells, int fixedStyle)
            {
                writer.WriteStartElement("row", Ns); writer.WriteAttributeString("r", (++rowIndex).ToString());
                for (int col = 0; col < cells.Length; col++)
                {
                    var value = cells[col]; bool number = value is decimal or int or long;
                    writer.WriteStartElement("c", Ns); writer.WriteAttributeString("r", $"{(char)('A' + col)}{rowIndex}");
                    writer.WriteAttributeString("s", (fixedStyle >= 0 ? fixedStyle : value is decimal ? 1 : number ? 0 : 4).ToString());
                    if (number) writer.WriteElementString("v", Ns, Convert.ToString(value, CultureInfo.InvariantCulture));
                    else
                    {
                        writer.WriteAttributeString("t", "inlineStr"); writer.WriteStartElement("is", Ns); writer.WriteStartElement("t", Ns);
                        writer.WriteAttributeString("xml", "space", null, "preserve");
                        writer.WriteString(new string((value?.ToString() ?? "").Where(c => c >= ' ' || c is '\r' or '\n' or '\t').ToArray()));
                        writer.WriteEndElement(); writer.WriteEndElement();
                    }
                    writer.WriteEndElement();
                }
                writer.WriteEndElement();
            }
        }
    }

    public static void Pdf(Stream output, LedgerReport report, CancellationToken ct = default)
    {
        if (report.ByTime.Length + report.ByCategory.Length > 5000) throw new FormatException("统计行数较多，请缩小日期范围，或导出 Excel。");
        using var fontStream = typeof(LedgerReportExporter).Assembly.GetManifestResourceStream("Ledger.Reports.NotoSansSC-Regular.ttf")
            ?? throw new InvalidDataException("缺少报表中文字体。");
        using var fontData = SKData.Create(fontStream); using var typeface = SKTypeface.FromData(fontData);
        using var font = new SKFont(typeface, 9); using var headingFont = new SKFont(typeface, 14);
        using var paint = new SKPaint { Color = new SKColor(30, 51, 48), IsAntialias = true };
        using var background = new SKPaint { Color = new SKColor(231, 242, 238) };
        using var rule = new SKPaint { Color = new SKColor(215, 225, 221), StrokeWidth = .5f };
        using var pdf = SKDocument.CreatePdf(output, new SKDocumentPdfMetadata { Title = "小账本收支统计", Author = "街商汇" });
        SKCanvas canvas = null; float y = 0; int page = 0;
        float[] widths = [118, 36, 25, 71, 71, 71, 71, 72];
        string[] headers = ["期间／分类", "币种", "笔数", "收入", "净支出", "差额", "不计收支", "已抵减退款"];
        void Text(string value, float x, float baseline, SKFont currentFont = null) => canvas.DrawText(value, x, baseline, SKTextAlign.Left, currentFont ?? font, paint);
        void EndPage()
        {
            if (canvas is null) return;
            Text($"第 {page} 页 · 收支差额不代表账户余额", 30, 820); pdf.EndPage(); canvas = null;
        }
        void Page(string section)
        {
            EndPage(); page++; canvas = pdf.BeginPage(595, 842);
            Text("小账本 · 收支统计", 30, 38, headingFont);
            Text($"{report.From:yyyy-MM-dd} 至 {report.To:yyyy-MM-dd} · 退款按发生日抵减原分类支出 · 金额按币种分开", 30, 58);
            Text(section, 30, 83, headingFont); y = 96;
            canvas.DrawRect(30, y, 535, 22, background); float x = 34;
            for (int col = 0; col < headers.Length; col++) { Text(headers[col], x, y + 15); x += widths[col]; }
            y += 22;
        }
        List<string> Wrap(string value, float width)
        {
            var lines = new List<string>(); var line = new StringBuilder();
            foreach (char ch in value)
            {
                if (ch == '\r') continue;
                if (ch == '\n' || line.Length > 0 && font.MeasureText(line.ToString() + ch) > width)
                { lines.Add(line.ToString()); line.Clear(); if (ch == '\n') continue; }
                line.Append(ch);
            }
            lines.Add(line.ToString()); return lines;
        }
        void Table(string section, IEnumerable<LedgerStatistic> rows)
        {
            Page(section); int count = 0;
            foreach (var row in rows)
            {
                ct.ThrowIfCancellationRequested(); count++;
                var label = Wrap(row.Label, widths[0] - 8); float height = Math.Max(24, label.Count * 13 + 8);
                if (y + height > 794) Page(section + "（续）");
                if (row.Label == "合计") canvas.DrawRect(30, y, 535, height, background);
                for (int line = 0; line < label.Count; line++) Text(label[line], 34, y + 16 + line * 13);
                string[] values = [row.Currency, row.Count.ToString(CultureInfo.InvariantCulture), row.Income.ToString("N2", CultureInfo.InvariantCulture), row.Expense.ToString("N2", CultureInfo.InvariantCulture), row.Net.ToString("N2", CultureInfo.InvariantCulture), row.Neutral.ToString("N2", CultureInfo.InvariantCulture), row.Refund.ToString("N2", CultureInfo.InvariantCulture)];
                float x = 30 + widths[0];
                for (int col = 1; col < widths.Length; col++)
                { string value = values[col - 1]; Text(value, col <= 2 ? x + 4 : x + widths[col] - 4 - font.MeasureText(value), y + 16); x += widths[col]; }
                y += height; canvas.DrawLine(30, y, 565, y, rule);
            }
            if (count == 0) Text("所选日期内没有流水。", 34, y + 18);
        }
        Table("按时间统计", report.ByTime.Concat(report.Totals));
        Table("按分类统计", report.ByCategory.Concat(report.Totals));
        EndPage(); pdf.Close();
    }
}
