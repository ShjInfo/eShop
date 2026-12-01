using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using eShop.Platform.AI;

namespace eShop.ClientApp.Services.PersonalLedger;

public sealed record LedgerSmsDraft(LedgerEntry Entry, string[] Warnings);

public static class LedgerSmsParser
{
    public static string LegacyId(string message, DateTime occurredAt) => LedgerEntry.Key("银行短信",
        Regex.Replace(message.Normalize(NormalizationForm.FormKC), @"\s+", "", RegexOptions.CultureInvariant, TimeSpan.FromMilliseconds(200)) + "|" + occurredAt.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture));
    private static MatchCollection Matches(string text, string pattern) => Regex.Matches(text, pattern, RegexOptions.CultureInvariant, TimeSpan.FromMilliseconds(200));
    public static LedgerSmsDraft Parse(string message, DateTime now, LedgerRecognitionRule rule = null)
    {
        if (string.IsNullOrWhiteSpace(message) || message.Length > 4000) throw new FormatException("请粘贴一条不超过 4000 字的银行成交短信。");
        var text = message.Normalize(NormalizationForm.FormKC);
        if (Matches(text, "验证码|动态密码|校验码|交易失败|支付失败|消费失败|未成功|待支付|账单提醒|还款提醒|消费撤销").Count > 0)
            throw new FormatException("这条短信包含验证码、失败状态或待办提醒，请使用已完成的交易通知；也可手工核对后记账。");
        const string amountPattern = @"(?<![\d.,])(?:(?<currency>人民币|RMB|CNY|美元|USD|港币|HKD|欧元|EUR|英镑|GBP|[¥￥$€])\s*(?<amount>\d+(?:,\d{3})*(?:\.\d{1,2})?)(?:元)?|(?<amount>\d+(?:,\d{3})*(?:\.\d{1,2})?)\s*(?<currency>美元|港元|欧元|英镑|元))(?![\d.])";
        var candidates = new List<(Match Amount, string Verb)>();
        foreach (Match amount in rule is null ? Matches(text, amountPattern) : Matches(text, "(?!)"))
        {
            string prefix = text[..amount.Index];
            var verbs = Matches(prefix, "消费|支出|支付|扣款|支取|收入|入账|存入|退款|退货|还款|转出|转入");
            if (verbs.Count == 0) continue;
            var verb = verbs[^1];
            string beforeVerb = prefix[Math.Max(0, verb.Index - 6)..verb.Index];
            if (Matches(beforeVerb, "累计|本期|本月|账单|应还|最低|合计").Count > 0) continue;
            string between = prefix[verb.Index..];
            if (between.Length > 60 || Matches(between, "余额|额度|累计|手续费|利息|最低|应还|待还|合计|折合").Count > 0) continue;
            candidates.Add((amount, verb.Value));
        }
        if (rule is not null)
        {
            LedgerRecognitionValidation.Validate(rule, "sms", 0);
            var located = Matches(text, Regex.Escape(rule.AmountPrefix) + @"\s*(?<amount>\d+(?:,\d{3})*(?:\.\d{1,2})?)(?![\d.,])\s*" + Regex.Escape(rule.AmountSuffix));
            if (located.Count != 1) throw new FormatException("金额定位不唯一，请拆成单笔交易，或改用手工记账。");
            foreach (Match amount in located)
            {
                string prefix = text[..amount.Index];
                int separator = prefix.LastIndexOfAny(['，', ',', '。', '；', ';', '\n']);
                string preceding = prefix[Math.Max(separator + 1, prefix.Length - 8)..];
                if (Matches(preceding, "累计|本期|本月|账单|应还|最低|合计|余额|额度|手续费").Count > 0) continue;
                candidates.Add((amount, rule.Direction switch { "收入" => "入账", "不计收支" => "转出", "退款" => "退款", _ => "支出" }));
            }
        }
        if (candidates.Count != 1) throw new FormatException(candidates.Count == 0 ? "未能可靠识别交易金额，请检查短信，或改用手工记账。" : "识别到多个交易金额，请拆成单条交易短信，或手工核对记账。");
        var candidate = candidates[0];
        var amountValue = decimal.Parse(candidate.Amount.Groups["amount"].Value.Replace(",", ""), CultureInfo.InvariantCulture);
        string currency = candidate.Amount.Groups["currency"].Value switch
        { "美元" or "USD" or "$" => "USD", "港币" or "港元" or "HKD" => "HKD", "欧元" or "EUR" or "€" => "EUR", "英镑" or "GBP" => "GBP", _ => "CNY" };
        if (rule is not null) currency = rule.Currency;
        string direction = candidate.Verb is "退款" or "退货" or "收入" or "入账" or "存入" ? "收入" : candidate.Verb is "还款" or "转出" or "转入" ? "不计收支" : "支出";
        var warnings = new List<string> { "短信识别仅生成候选，请核对交易是否真实完成，以及是否已通过其他来源记入。" };
        DateTime date = now;
        var dates = Matches(text, @"(?<![\d.,])(?:(?<year>20\d{2})[-/.年](?<month>0?[1-9]|1[0-2])[-/.月](?<day>0?[1-9]|[12]\d|3[01])日?|(?<month>0?[1-9]|1[0-2])[-/月](?<day>0?[1-9]|[12]\d|3[01])日?)(?![\d.,])");
        if (dates.Count > 0)
        {
            var match = dates[0]; bool suppliedYear = match.Groups["year"].Success;
            int year = suppliedYear ? int.Parse(match.Groups["year"].Value, CultureInfo.InvariantCulture) : now.Year;
            try
            {
                date = new DateTime(year, int.Parse(match.Groups["month"].Value, CultureInfo.InvariantCulture), int.Parse(match.Groups["day"].Value, CultureInfo.InvariantCulture));
                if (!suppliedYear && date.Date > now.Date.AddDays(2)) date = date.AddYears(-1);
            }
            catch (ArgumentOutOfRangeException) { throw new FormatException("短信日期无法识别，请手工填写日期。"); }
            if (!suppliedYear) warnings.Add("短信未写年份，已根据本机日期推测，请核对年份。");
            var times = Matches(text[(match.Index + match.Length)..], @"(?<!\d)(?<hour>\d{1,2})[:时](?<minute>\d{2})(?::(?<second>\d{2}))?");
            if (times.Count > 0)
            {
                var time = times[0]; int hour = int.Parse(time.Groups["hour"].Value), minute = int.Parse(time.Groups["minute"].Value);
                int second = time.Groups["second"].Success ? int.Parse(time.Groups["second"].Value) : 0;
                if (hour > 23 || minute > 59 || second > 59) throw new FormatException("短信时间无效，请手工核对。");
                date = date.AddHours(hour).AddMinutes(minute).AddSeconds(second);
            }
            else warnings.Add("短信未写交易时分，时间暂设为当天 00:00，请核对。");
        }
        else warnings.Add("未识别日期，暂用本机当前时间，请核对后保存。");
        var bank = Matches(text, @"[【\[](?<bank>[^】\]]{2,20})[】\]]").Cast<Match>().FirstOrDefault(x => x.Groups["bank"].Value.Contains("银行"))?.Groups["bank"].Value ?? "银行短信";
        var tail = Matches(text, @"(?:尾号|尾数|后四位)\s*[*＊Xx]*\s*(?<tail>\d{4})(?!\d)").Cast<Match>().FirstOrDefault()?.Groups["tail"].Value;
        var merchant = Matches(text, @"(?:在|向|于商户)(?<merchant>[^，。；,;]{1,50}?)(?:消费|支付|支出)").Cast<Match>().FirstOrDefault()?.Groups["merchant"].Value ?? bank;
        var normalized = Regex.Replace(text, @"\s+", "", RegexOptions.CultureInvariant, TimeSpan.FromMilliseconds(200));
        var entry = new LedgerEntry { Id = LedgerEntry.Key("银行短信", normalized), OccurredAt = date, Amount = amountValue, Currency = currency,
            Direction = direction, Source = "银行短信", Counterparty = merchant, Category = candidate.Verb is "退款" or "退货" ? "退款" : "其他",
            Reference = LedgerEntry.Key("银行短信", normalized), Note = bank + (tail is null ? "" : $" · 卡尾号 {tail}") + " · 短信解析后人工确认" };
        entry.Validate(); return new(entry, warnings.ToArray());
    }
}
