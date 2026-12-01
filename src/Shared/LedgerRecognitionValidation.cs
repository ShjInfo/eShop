using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace eShop.Platform.AI;

public static class LedgerRecognitionValidation
{
    public static readonly string[] Fields = ["date", "amount", "debit", "credit", "direction", "currency", "counterparty", "note", "reference", "status"];
    public static readonly string[] SafeHeaders = ["交易时间", "交易日期", "交易创建时间", "记账日期", "记账时间", "账务日期", "入账日期", "发生时间", "日期", "时间", "金额", "金额(元)", "金额（元）", "交易金额", "发生额", "借方发生额", "贷方发生额", "借方金额", "贷方金额", "支出金额", "收入金额", "支出", "收入", "收支", "收/支", "收/支/不计收支", "收支方向", "借贷标志", "借贷", "币种", "交易币种", "对方账户名称", "对方户名", "交易对方", "商户名称", "摘要", "交易摘要", "备注", "商品", "商品说明", "交易类型", "交易单号", "交易订单号", "来源单号", "流水号", "交易流水号", "商户单号", "当前状态", "交易状态", "支付方式", "序号", "余额", "账户余额", "date", "time", "amount", "debit", "credit", "currency", "description", "reference", "balance", "type"];
    public static readonly string[] SafePrefixes = ["消费人民币", "支付人民币", "支出人民币", "扣款人民币", "收入人民币", "入账人民币", "消费", "支出", "支付", "扣款", "收入", "入账", "存入", "转入", "转出", "还款", "退款", "退货", "人民币", "RMB", "CNY", "USD", "HKD", "EUR", "spent", "debit", "credit", "payment", "received", "amount"];
    public static string Redact(string text)
    {
        text = text.Normalize(NormalizationForm.FormKC);
        if (Regex.IsMatch(text, "验证码|动态密码|校验码|password|one.time.code|交易失败|支付失败|消费失败|未成功|待支付|账单提醒|还款提醒|消费撤销", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, TimeSpan.FromMilliseconds(100)))
            throw new FormatException("包含验证码或密码的内容不能发送给 AI，请使用已完成的交易通知。");
        text = Regex.Replace(text, @"(?<label>尾号|尾数|后四位|卡号|账号|账户)\s*[:：]?\s*[*＊xX]*\s*\d{4,}", "${label}[号码已隐藏]", RegexOptions.CultureInvariant, TimeSpan.FromMilliseconds(100));
        return Regex.Replace(text, @"\d{6,}", "[长号码已隐藏]", RegexOptions.CultureInvariant, TimeSpan.FromMilliseconds(100));
    }
    public static string TemplateKey(string kind, string source, string[] headers) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(JsonSerializer.Serialize(new { kind, source, headers }))));
    public static void Validate(LedgerRecognitionRule rule, string kind, int headerCount)
    {
        if (rule is null || rule.AmountPrefix is null || rule.AmountSuffix is null || rule.Kind != kind || kind is not ("columns" or "sms") || rule.Columns is null || rule.Columns.Count > Fields.Length ||
            rule.Columns.Any(x => !Fields.Contains(x.Key, StringComparer.Ordinal) || x.Value < 0 || x.Value >= headerCount) ||
            rule.Direction is not ("支出" or "收入" or "不计收支" or "退款") || !Regex.IsMatch(rule.Currency ?? "", "^[A-Z]{3}$"))
            throw new FormatException("识别字段映射无效，请手工核对。");
        if (kind == "columns" && (!rule.Columns.ContainsKey("date") || !(rule.Columns.ContainsKey("amount") || rule.Columns.ContainsKey("debit") && rule.Columns.ContainsKey("credit"))))
            throw new FormatException("需要日期列，以及金额列或借方／贷方金额列。");
        if (kind == "sms" && (rule.Columns.Count != 0 || string.IsNullOrWhiteSpace(rule.AmountPrefix) || rule.AmountPrefix.Length > 30 || rule.AmountSuffix.Length > 12 ||
            Regex.IsMatch(rule.AmountPrefix + rule.AmountSuffix, @"\d|余额|额度|手续费|合计|累计|最低|应还|待还|https?://|[\r\n]", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, TimeSpan.FromMilliseconds(100))))
            throw new FormatException("短信金额定位规则无效，不能把余额、额度或汇总金额作为交易金额。");
    }
    public static bool CanContribute(LedgerRecognitionRule rule, string[] headers)
    {
        if (rule is null || headers is null || headers.Any(x => x is null)) return false;
        try { Validate(rule, rule.Kind, headers.Length); }
        catch (FormatException) { return false; }
        return rule.Kind == "columns" ? headers.Length is > 0 and <= 50 && headers.All(x => SafeHeaders.Contains(x.Trim(), StringComparer.OrdinalIgnoreCase))
            : headers.Length == 0 && SafePrefixes.Contains(rule.AmountPrefix.Trim(), StringComparer.OrdinalIgnoreCase) && new[] { "", "元", "人民币", "RMB", "CNY", "USD", "HKD", "EUR" }.Contains(rule.AmountSuffix.Trim(), StringComparer.OrdinalIgnoreCase);
    }
    public static void ValidateHeaders(LedgerRecognitionRule rule, string[] headers)
    {
        Validate(rule, "columns", headers.Length);
        if (rule.Columns.ContainsKey("amount") && (rule.Columns.ContainsKey("debit") || rule.Columns.ContainsKey("credit")))
            throw new FormatException("交易金额与借贷金额请选择一种映射方式，不能混用。");
        foreach (var field in new[] { "amount", "debit", "credit" })
            if (rule.Columns.TryGetValue(field, out int i) && Regex.IsMatch(headers[i], "余额|额度|累计|合计|balance|limit", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, TimeSpan.FromMilliseconds(100)))
                throw new FormatException("余额、额度和合计列不能作为交易金额。");
        if (rule.Columns.Values.Distinct().Count() != rule.Columns.Count)
            throw new FormatException("同一列不能同时映射到多个字段。");
    }
}
