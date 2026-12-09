using System.Globalization;
using System.IO.Compression;
using System.Text.RegularExpressions;
using System.Xml;
using System.Xml.Linq;
using ClosedXML.Excel;

namespace eShop.Shop.API;

internal static partial class XlsxReportWriter
{
    internal const string AmountFormat = "#,##0.0000";
    private const int HeaderRow = 3;
    private const string SheetPart = "xl/worksheets/sheet1.xml";

    internal static void Write(Stream destination, ReportDocument document, CancellationToken ct)
    {
        // ClosedXML creates the workbook and styles. Stream the data into its worksheet part to avoid
        // retaining a ClosedXML cell object and a shared-string entry for each exported value.
        using var template = CreateTemplate(document);
        using var input = new ZipArchive(template, ZipArchiveMode.Read);
        if (input.GetEntry(SheetPart) is null)
            throw new InvalidDataException("The workbook template is missing its worksheet.");
        using var output = new ZipArchive(destination, ZipArchiveMode.Create, leaveOpen: true);
        foreach (var part in input.Entries)
        {
            ct.ThrowIfCancellationRequested();
            using var source = part.Open();
            using var target = output.CreateEntry(part.FullName, CompressionLevel.Fastest).Open();
            if (part.FullName == SheetPart)
                WriteSheet(source, target, document, ct);
            else
                source.CopyTo(target);
        }
    }

    private static MemoryStream CreateTemplate(ReportDocument document)
    {
        using var workbook = new XLWorkbook();
        workbook.Properties.Author = "eShop";
        workbook.Properties.LastModifiedBy = "eShop";
        var name = SheetName($"{document.Title} {document.Period}");
        var sheet = workbook.AddWorksheet(name);
        sheet.Cell(1, 1).Value = document.Title;
        sheet.Row(1).Style.Font.Bold = true;
        sheet.Range(2, 1, 2, document.Columns.Length).Merge();
        sheet.Cell(2, 1).Value = FormattableString.Invariant($"期间：{document.Period}    制表时间（UTC）：{document.GeneratedAt:yyyy-MM-dd HH:mm:ss}");
        sheet.SheetView.FreezeRows(HeaderRow);
        sheet.PageSetup.SetRowsToRepeatAtTop(1, HeaderRow);
        sheet.PageSetup.Footer.Center.AddText("第 ");
        sheet.PageSetup.Footer.Center.AddText(XLHFPredefinedText.PageNumber);
        sheet.PageSetup.Footer.Center.AddText(" / ");
        sheet.PageSetup.Footer.Center.AddText(XLHFPredefinedText.NumberOfPages);
        sheet.PageSetup.Footer.Center.AddText(" 页");

        for (var i = 0; i < document.Columns.Length; i++)
        {
            var column = sheet.Column(i + 1);
            column.Width = document.Columns[i] is "科目名称" or "辅助核算" or "来源" ? 30 : 22;
            column.Style.Alignment.WrapText = true;
            sheet.Cell(HeaderRow, i + 1).Value = document.Columns[i];
        }
        sheet.Row(HeaderRow).Style.Font.Bold = true;

        // These temporary cells register the text and amount styles and are replaced by streamed rows.
        var text = sheet.Cell(HeaderRow + 1, 1);
        text.Value = " ";
        text.Style.Alignment.WrapText = true;
        var amount = sheet.Cell(HeaderRow + 1, 2);
        amount.Value = 0;
        amount.Style.NumberFormat.Format = AmountFormat;

        var stream = new MemoryStream();
        workbook.SaveAs(stream);
        stream.Position = 0;
        return stream;
    }

    internal static string SheetName(string value)
    {
        var name = InvalidSheetCharacters().Replace(value, "").Trim().Trim('\'');
        if (name.Length > 31)
            name = name[..(char.IsHighSurrogate(name[30]) ? 30 : 31)].TrimEnd('\'');
        return string.IsNullOrWhiteSpace(name) ? "报表" : name;
    }

    private static void WriteSheet(Stream source, Stream destination, ReportDocument document, CancellationToken ct)
    {
        var root = XDocument.Load(source).Root!;
        var ns = root.Name.Namespace;
        var sheetData = root.Element(ns + "sheetData")!;
        var sample = sheetData.Elements(ns + "row").Last();
        var styles = sample.Elements(ns + "c").Select(cell => cell.Attribute("s")!.Value).ToArray();
        var columnLetters = Enumerable.Range(1, document.Columns.Length).Select(column => XLHelper.GetColumnLetterFromNumber(column)).ToArray();
        sample.Remove();
        root.Element(ns + "dimension")?.Remove();

        using var writer = XmlWriter.Create(destination);
        writer.WriteStartElement(root.GetPrefixOfNamespace(ns), root.Name.LocalName, ns.NamespaceName);
        foreach (var attribute in root.Attributes())
        {
            if (attribute.IsNamespaceDeclaration)
                writer.WriteAttributeString(attribute.Name.LocalName == "xmlns" ? null : "xmlns",
                    attribute.Name.LocalName, "http://www.w3.org/2000/xmlns/", attribute.Value);
            else
                writer.WriteAttributeString(root.GetPrefixOfNamespace(attribute.Name.Namespace), attribute.Name.LocalName,
                    attribute.Name.NamespaceName, attribute.Value);
        }

        foreach (var element in root.Elements())
        {
            if (element != sheetData)
            {
                element.WriteTo(writer);
                continue;
            }
            writer.WriteStartElement("sheetData", ns.NamespaceName);
            foreach (var row in sheetData.Elements())
                row.WriteTo(writer);
            var rowNumber = HeaderRow;
            foreach (var row in document.TableRows())
            {
                ct.ThrowIfCancellationRequested();
                var rowReference = (++rowNumber).ToString(CultureInfo.InvariantCulture);
                writer.WriteStartElement("row", ns.NamespaceName);
                writer.WriteAttributeString("r", rowReference);
                for (var column = 0; column < row.Length; column++)
                {
                    if (row[column] is { } value)
                        WriteCell(writer, ns.NamespaceName, columnLetters[column] + rowReference, styles, value);
                }
                writer.WriteEndElement();
            }
            writer.WriteEndElement();
        }
        writer.WriteEndElement();
    }

    private static void WriteCell(XmlWriter writer, string ns, string reference, string[] styles, object value)
    {
        writer.WriteStartElement("c", ns);
        writer.WriteAttributeString("r", reference);
        writer.WriteAttributeString("s", value is decimal ? styles[1] : styles[0]);
        if (value is decimal amount && (decimal)(double)amount == amount)
        {
            writer.WriteElementString("v", ns, amount.ToString(CultureInfo.InvariantCulture));
        }
        else
        {
            // Excel has 15 significant digits. Keep amounts that exceed its precision as exact text.
            writer.WriteAttributeString("t", "inlineStr");
            writer.WriteStartElement("is", ns);
            writer.WriteStartElement("t", ns);
            writer.WriteAttributeString("xml", "space", "http://www.w3.org/XML/1998/namespace", "preserve");
            var text = value is decimal exact ? exact.ToString("0.0000", CultureInfo.InvariantCulture)
                : Convert.ToString(value, CultureInfo.InvariantCulture)!;
            writer.WriteString(EscapedText().Replace(text, match => $"_x{(int)match.Value[0]:X4}_{match.Value[1..]}"));
            writer.WriteEndElement();
            writer.WriteEndElement();
        }
        writer.WriteEndElement();
    }

    [GeneratedRegex(@"[\x00-\x1F\x7F:\\/?*\[\]]")]
    private static partial Regex InvalidSheetCharacters();

    [GeneratedRegex(@"_x[0-9a-fA-F]{4}_|[\x00-\x08\x0B\x0C\x0E-\x1F\uFFFE\uFFFF]")]
    private static partial Regex EscapedText();
}
