using System.Globalization;
using System.IO.Compression;
using System.Text;
using System.Xml.Linq;

namespace eShop.ClientApp.Services.PersonalLedger;

public static class LedgerImporter
{
    public const int MaxBytes = 10 * 1024 * 1024;
    private const int MaxRows = 50000;
    private static readonly CultureInfo Invariant = CultureInfo.InvariantCulture;

    public static async Task<LedgerImportResult> ReadAsync(Stream stream, string filename)
        => Parse(await ReadRowsAsync(stream, filename));

    public static async Task<List<string[]>> ReadRowsAsync(Stream stream, string filename)
    {
        using var buffer = new MemoryStream();
        var block = new byte[81920];
        int read;
        while ((read = await stream.ReadAsync(block)) > 0)
        {
            if (buffer.Length + read > MaxBytes) throw new FormatException("账单文件不能超过 10 MB，请分时段导出。");
            buffer.Write(block, 0, read);
        }
        buffer.Position = 0;
        var extension = Path.GetExtension(filename).ToLowerInvariant();
        List<string[]> rows;
        if (extension == ".xlsx") rows = ReadWorkbook(buffer);
        else if (extension == ".csv")
        {
            var bytes = buffer.ToArray();
            string csv;
            try { csv = new UTF8Encoding(false, true).GetString(bytes); }
            catch (DecoderFallbackException)
            {
                Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
                csv = Encoding.GetEncoding("GB18030", EncoderFallback.ExceptionFallback, DecoderFallback.ExceptionFallback).GetString(bytes);
            }
            rows = ReadCsv(csv);
        }
        else throw new FormatException("请选择解压后的 CSV 或 XLSX 账单；暂不支持 ZIP、PDF 和旧版 XLS。");
        return rows;
    }

    internal static List<string[]> ReadCsv(string text)
    {
        text = text.TrimStart('\uFEFF');
        var rows = new List<string[]>();
        var row = new List<string>();
        var cell = new StringBuilder();
        bool quoted = false;
        for (int i = 0; i < text.Length; i++)
        {
            char ch = text[i];
            if (ch == '"')
            {
                if (quoted && i + 1 < text.Length && text[i + 1] == '"') { cell.Append('"'); i++; }
                else if (quoted || cell.ToString().Trim().Length == 0) quoted = !quoted;
                else cell.Append(ch);
            }
            else if (!quoted && ch == ',') { row.Add(cell.ToString()); cell.Clear(); }
            else if (!quoted && ch is '\r' or '\n')
            {
                if (ch == '\r' && i + 1 < text.Length && text[i + 1] == '\n') i++;
                row.Add(cell.ToString()); cell.Clear(); rows.Add(row.ToArray()); row.Clear();
                if (rows.Count > MaxRows) throw new FormatException("账单行数过多，请分时段导入。");
            }
            else cell.Append(ch);
        }
        if (quoted) throw new FormatException("CSV 引号不完整，请重新导出原始账单。");
        if (cell.Length > 0 || row.Count > 0) { row.Add(cell.ToString()); rows.Add(row.ToArray()); }
        return rows;
    }

    private static List<string[]> ReadWorkbook(Stream stream)
    {
        using var zip = new ZipArchive(stream, ZipArchiveMode.Read, true);
        if (zip.Entries.Sum(x => x.Length) > 32 * 1024 * 1024) throw new FormatException("账单解压后过大，请分时段导出。");
        XNamespace ns = "http://schemas.openxmlformats.org/spreadsheetml/2006/main";
        XDocument Load(ZipArchiveEntry entry) { using var source = entry.Open(); return XDocument.Load(source); }
        var sharedFile = zip.GetEntry("xl/sharedStrings.xml");
        var shared = sharedFile is null ? [] : Load(sharedFile).Descendants(ns + "si")
            .Select(x => string.Concat(x.Descendants(ns + "t").Select(t => t.Value))).ToArray();
        var sheets = zip.Entries.Where(x => x.FullName.StartsWith("xl/worksheets/sheet", StringComparison.Ordinal) && x.FullName.EndsWith(".xml")).OrderBy(x => x.FullName).ToArray();
        List<string[]> first = null;
        foreach (var sheet in sheets)
        {
            var result = new List<string[]>();
            foreach (var row in Load(sheet).Descendants(ns + "row"))
            {
                var values = new SortedDictionary<int, string>();
                int sequential = 0;
                foreach (var cell in row.Elements(ns + "c"))
                {
                    string address = (string)cell.Attribute("r") ?? "";
                    int column = 0;
                    foreach (char letter in address.TakeWhile(char.IsLetter)) column = column * 26 + char.ToUpperInvariant(letter) - 'A' + 1;
                    column = column == 0 ? sequential : column - 1;
                    if (column > 100) throw new FormatException("账单列数超出支持范围。");
                    string value = cell.Element(ns + "v")?.Value ?? string.Concat(cell.Descendants(ns + "t").Select(x => x.Value));
                    if ((string)cell.Attribute("t") == "s" && int.TryParse(value, out int index) && index >= 0 && index < shared.Length) value = shared[index];
                    values[column] = value; sequential = column + 1;
                }
                if (values.Count > 0) result.Add(Enumerable.Range(0, values.Keys.Max() + 1).Select(i => values.GetValueOrDefault(i, "")).ToArray());
                if (result.Count > MaxRows) throw new FormatException("账单行数过多，请分时段导入。");
            }
            first ??= result;
            if (FindHeader(result) >= 0) return result;
        }
        return first ?? throw new FormatException("未找到工作表，请使用账单明细文件。");
    }

    private static string Clean(string value) => (value ?? "").Trim().Trim('\uFEFF').Trim();
    private static bool Has(string[] row, params string[] names) => row.Any(cell => names.Contains(Clean(cell)));
    private static int FindHeader(List<string[]> rows) => rows.FindIndex(row =>
        Has(row, "交易时间", "交易创建时间", "发生时间") && Has(row, "收/支", "收支", "收/支/不计收支") &&
        Has(row, "金额(元)", "金额（元）", "金额"));

    internal static LedgerImportResult Parse(List<string[]> rows)
    {
        int headerIndex = FindHeader(rows);
        if (headerIndex < 0) throw new FormatException("未识别账单表头，需要交易时间、收/支和金额列。");
        var header = rows[headerIndex].Select(Clean).ToArray();
        bool backup = header.Contains("小账本ID");
        string source = backup ? "" : header.Contains("交易订单号") || header.Contains("交易创建时间") ? "支付宝" : "微信";
        string Get(string[] row, params string[] names)
        {
            int index = Array.FindIndex(header, x => names.Contains(x));
            return index < 0 || index >= row.Length ? "" : Clean(row[index]);
        }
        var entries = new List<LedgerEntry>();
        var errors = new List<string>();
        int skipped = 0;
        for (int rowIndex = headerIndex + 1; rowIndex < rows.Count; rowIndex++)
        {
            var row = rows[rowIndex];
            string time = Get(row, "交易时间", "交易创建时间", "发生时间");
            if (row.All(string.IsNullOrWhiteSpace) || time.StartsWith("---") || string.IsNullOrWhiteSpace(time) && row.Length <= 1) continue;
            int line = rowIndex + 1;
            string status = Get(row, "当前状态", "交易状态");
            if (status.Contains("关闭") || status.Contains("失败") || status.Contains("撤销") || status.Contains("待") || status.Contains("未付款") || status.Contains("处理中")) { skipped++; continue; }
            if (status.Contains("退款") && Get(row, "收/支", "收支", "收/支/不计收支") == "支出")
            { errors.Add($"第 {line} 行包含退款状态，请按实际付款和退款金额手工核对补记。"); continue; }
            string direction = Get(row, "收/支", "收支", "收/支/不计收支");
            direction = direction is "/" or "不计收支" or "其他" or "不计收入支出" ? "不计收支" : direction;
            string amountText = Get(row, "金额(元)", "金额（元）", "金额").Replace("¥", "").Replace("￥", "").Replace(",", "");
            if (!DateTime.TryParse(time, Invariant, DateTimeStyles.AllowWhiteSpaces, out var date))
            {
                if (double.TryParse(time, NumberStyles.Float, Invariant, out var serial) && serial > 1 && serial < 2958465) date = DateTime.FromOADate(serial);
                else { errors.Add($"第 {line} 行日期无法识别。"); continue; }
            }
            if (direction is not ("支出" or "收入" or "不计收支" or "退款") || direction == "退款" && !backup || !decimal.TryParse(amountText, NumberStyles.Number, Invariant, out var amount) || amount <= 0 || decimal.Round(amount, 2) != amount)
            { errors.Add($"第 {line} 行收支类型或金额无效。"); continue; }
            string reference = Get(row, "交易单号", "交易订单号", "来源单号");
            string party = Get(row, "交易对方");
            string note = string.Join(" · ", new[] { Get(row, "商品", "商品说明", "备注"), Get(row, "交易类型") }.Where(x => x.Length > 0));
            string entrySource = backup ? Get(row, "来源") : source;
            string id = backup ? Get(row, "小账本ID") : LedgerEntry.Key(source, reference.Length > 0 ? reference : $"{date:O}|{direction}|{amount.ToString(Invariant)}|{party}|{note}");
            if (string.IsNullOrWhiteSpace(id)) { errors.Add($"第 {line} 行缺少账本编号。"); continue; }
            var entry = new LedgerEntry { Id = id, OccurredAt = date, Direction = direction, Amount = amount,
                Currency = backup ? Get(row, "币种") : "CNY", Category = backup ? Get(row, "分类") : "其他",
                Counterparty = party, Note = note, Source = entrySource, Reference = reference, RefundOf = backup ? Get(row, "退款原流水ID") : "" };
            try { entry.Validate(); entries.Add(entry); }
            catch (FormatException) { errors.Add($"第 {line} 行内容超出支持范围。"); }
        }
        return new(entries, skipped, errors);
    }

    public static string Export(IEnumerable<LedgerEntry> entries)
    {
        // Neutralize spreadsheet formula prefixes without changing the imported display value (Trim removes the tab).
        static string Cell(string value)
        {
            if (value.TrimStart().FirstOrDefault() is '=' or '+' or '-' or '@') value = "\t" + value;
            return "\"" + value.Replace("\"", "\"\"") + "\"";
        }
        var text = new StringBuilder("\uFEFF小账本ID,发生时间,收支,金额,币种,分类,交易对方,备注,来源,来源单号,退款原流水ID\r\n");
        foreach (var entry in entries)
            text.AppendLine(string.Join(",", new[] { entry.Id, entry.OccurredAt.ToString("yyyy-MM-dd HH:mm:ss", Invariant), entry.Direction,
                entry.Amount.ToString("0.00", Invariant), entry.Currency, entry.Category, entry.Counterparty, entry.Note, entry.Source, entry.Reference, entry.RefundOf }.Select(Cell)));
        return text.ToString();
    }
}
