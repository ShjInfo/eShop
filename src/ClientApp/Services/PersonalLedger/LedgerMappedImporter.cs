using System.Globalization;
using eShop.Platform.AI;

namespace eShop.ClientApp.Services.PersonalLedger;

// AI supplies indices only. All dates, amounts, identities and statuses are parsed locally.
public static class LedgerMappedImporter
{
    public static LedgerImportResult Parse(IReadOnlyList<string[]> rows, int headerIndex, string source, LedgerRecognitionRule rule)
    {
        if (headerIndex < 0 || headerIndex >= rows.Count || source is not ("微信" or "支付宝" or "银行")) throw new FormatException("请选择账单来源和正确的表头行。");
        LedgerRecognitionValidation.ValidateHeaders(rule, rows[headerIndex]);
        string Get(string[] row, string field) => rule.Columns.TryGetValue(field, out int i) && i < row.Length ? row[i].Trim().TrimStart('\uFEFF') : "";
        static bool Amount(string text, out decimal value) => decimal.TryParse(text.Replace("¥", "").Replace("￥", "").Replace(",", "").Trim(), NumberStyles.Number, CultureInfo.InvariantCulture, out value) && decimal.Round(value, 2) == value;
        var entries = new List<LedgerEntry>(); var errors = new List<string>(); int skipped = 0;
        for (int index = headerIndex + 1; index < rows.Count; index++)
        {
            var row = rows[index]; if (row.All(string.IsNullOrWhiteSpace)) continue;
            try
            {
                string status = Get(row, "status");
                if (new[] { "失败", "撤销", "关闭", "待", "未付", "处理中" }.Any(status.Contains)) { skipped++; continue; }
                string dateText = Get(row, "date");
                if (!DateTime.TryParse(dateText, CultureInfo.InvariantCulture, DateTimeStyles.AllowWhiteSpaces, out var date))
                {
                    if (double.TryParse(dateText, NumberStyles.Float, CultureInfo.InvariantCulture, out double serial) && serial > 1 && serial < 2958465) date = DateTime.FromOADate(serial);
                    else throw new FormatException("日期无法识别");
                }
                string direction = Get(row, "direction");
                if (direction.Length == 0) direction = rule.Direction;
                direction = direction switch { "借" or "借方" or "D" => "支出", "贷" or "贷方" or "C" => "收入", "/" or "其他" or "不计收入支出" => "不计收支", _ => direction };
                decimal amount;
                if (rule.Columns.ContainsKey("amount"))
                { if (!Amount(Get(row, "amount"), out amount)) throw new FormatException("金额无效"); }
                else
                {
                    string debitText = Get(row, "debit"), creditText = Get(row, "credit");
                    decimal debit = 0, credit = 0;
                    if (debitText.Length > 0 && !Amount(debitText, out debit) || creditText.Length > 0 && !Amount(creditText, out credit) || debit < 0 || credit < 0 || (debit > 0) == (credit > 0))
                        throw new FormatException("借贷金额不明确");
                    amount = debit > 0 ? debit : credit; direction = debit > 0 ? "支出" : "收入";
                }
                if (direction == "退款" || status.Contains("退款")) throw new FormatException("退款须手工关联原支出后补记");
                string reference = Get(row, "reference"), currency = Get(row, "currency");
                if (currency.Length == 0) currency = rule.Currency;
                if (currency == "人民币") currency = "CNY";
                string party = Get(row, "counterparty"), note = Get(row, "note");
                // Stable across AI/manual mapping changes; changing a mapping cannot import the same source row twice.
                string id = LedgerEntry.Key(source, reference.Length > 0 ? reference : "mapped-row:" + System.Text.Json.JsonSerializer.Serialize(row));
                var entry = new LedgerEntry { Id = id, OccurredAt = date, Direction = direction, Amount = amount, Currency = currency.ToUpperInvariant(),
                    Category = "其他", Counterparty = party, Note = note, Source = source, Reference = reference };
                entry.Validate(); entries.Add(entry);
            }
            catch (Exception ex) when (ex is FormatException or ArgumentOutOfRangeException or OverflowException)
            { errors.Add($"第 {index + 1} 行：{(ex is FormatException ? ex.Message : "日期或金额超出范围")}，未导入。"); }
        }
        return new(entries, skipped, errors);
    }
}
