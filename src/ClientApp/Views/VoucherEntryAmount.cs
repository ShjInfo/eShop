using System.Globalization;
using System.Text;

namespace eShop.ClientApp.Views;

// Manual voucher amounts stay inside the accounting "yuan / jiao / fen" reading,
// while the backend keeps accepting four decimals for notes generated from business documents.
internal static class VoucherEntryAmount
{
    private static readonly string[] Digits = ["零", "壹", "贰", "叁", "肆", "伍", "陆", "柒", "捌", "玖"];
    private static readonly string[] Units = ["", "拾", "佰", "仟"];
    private static readonly string[] Groups = ["", "万", "亿"];

    internal static bool TryParse(string text, out decimal amount)
    {
        amount = 0;
        if (string.IsNullOrWhiteSpace(text))
            return true;
        var value = text.Trim().Replace(",", "").Replace("，", "").Replace(" ", "");
        if (!decimal.TryParse(value, NumberStyles.AllowDecimalPoint | NumberStyles.AllowLeadingSign,
                CultureInfo.InvariantCulture, out amount))
            return false;
        return Supports(amount);
    }

    internal static bool Supports(decimal amount) =>
        amount >= 0 && amount < 1_000_000_000_000m && decimal.Round(amount, 2) == amount;

    internal static string Format(decimal value) => value == 0 ? "" : Number(value);

    internal static string Total(decimal value) => Number(value);

    private static string Number(decimal value) => value.ToString("0.00", CultureInfo.InvariantCulture);

    // Null when the amount cannot be written with 角 / 分 only, for example a four-decimal cost share.
    internal static string Uppercase(decimal value)
    {
        if (value < 0 || value >= 1_000_000_000_000m || decimal.Round(value, 2) != value)
            return null;
        var integer = (long)decimal.Truncate(value);
        var fraction = (int)decimal.Round((value - integer) * 100m, 0);
        if (fraction == 100)
        {
            integer++;
            fraction = 0;
        }

        var text = new StringBuilder();
        if (integer == 0)
        {
            if (fraction == 0)
                return "零元整";
        }
        else
        {
            var groups = new List<int>();
            for (var rest = integer; rest > 0; rest /= 10000)
                groups.Add((int)(rest % 10000));
            for (var index = groups.Count - 1; index >= 0; index--)
            {
                var group = groups[index];
                if (group == 0)
                {
                    if (text.Length > 0 && text[^1] != '零')
                        text.Append('零');
                    continue;
                }
                if (text.Length > 0 && group < 1000 && text[^1] != '零')
                    text.Append('零');
                AppendGroup(text, group);
                text.Append(Groups[index]);
            }
            while (text.Length > 0 && text[^1] == '零')
                text.Length--;
            text.Append('元');
        }

        if (fraction == 0)
        {
            text.Append('整');
            return text.ToString();
        }

        var jiao = fraction / 10;
        var fen = fraction % 10;
        if (jiao == 0 && fen > 0 && integer > 0)
            text.Append('零');
        if (jiao > 0)
            text.Append(Digits[jiao]).Append('角');
        if (fen > 0)
            text.Append(Digits[fen]).Append('分');
        return text.ToString();
    }

    private static void AppendGroup(StringBuilder text, int value)
    {
        var zero = false;
        var unit = 1000;
        for (var index = 0; index < 4; index++, unit /= 10)
        {
            var digit = value / unit % 10;
            if (digit == 0)
            {
                if (text.Length > 0)
                    zero = true;
                continue;
            }
            if (zero)
            {
                if (text[^1] != '零')
                    text.Append('零');
                zero = false;
            }
            text.Append(Digits[digit]).Append(Units[3 - index]);
        }
    }
}
