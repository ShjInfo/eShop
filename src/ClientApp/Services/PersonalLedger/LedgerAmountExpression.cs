using System.Globalization;

namespace eShop.ClientApp.Services.PersonalLedger;

public static class LedgerAmountExpression
{
    public static decimal Evaluate(string expression)
    {
        if (string.IsNullOrWhiteSpace(expression) || expression.Length > 200) throw new FormatException("请输入金额或不超过 200 字的算式。");
        var text = expression.Replace('×', '*').Replace('÷', '/').Replace('（', '(').Replace('）', ')').Replace('−', '-');
        int position = 0, depth = 0;
        void Space() { while (position < text.Length && char.IsWhiteSpace(text[position])) position++; }
        bool Take(char token) { Space(); if (position >= text.Length || text[position] != token) return false; position++; return true; }
        decimal Number()
        {
            Space();
            if (++depth > 32) throw new FormatException("括号或正负号嵌套过多。");
            try
            {
                if (Take('+')) return Number();
                if (Take('-')) return -Number();
                if (Take('('))
                {
                    decimal inner = Sum(); if (!Take(')')) throw new FormatException("请补齐右括号。"); return inner;
                }
                Space(); int start = position;
                while (position < text.Length && (char.IsAsciiDigit(text[position]) || text[position] == '.')) position++;
                if (start == position || !decimal.TryParse(text[start..position], NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out decimal value))
                    throw new FormatException("金额算式无效，请使用数字、小数点、四则运算和括号。");
                return value;
            }
            finally { depth--; }
        }
        decimal Product()
        {
            decimal value = Number();
            while (true)
            {
                if (Take('*')) value *= Number();
                else if (Take('/')) { decimal divisor = Number(); if (divisor == 0) throw new FormatException("除数不能为零。"); value /= divisor; }
                else return value;
            }
        }
        decimal Sum()
        {
            decimal value = Product();
            while (true) { if (Take('+')) value += Product(); else if (Take('-')) value -= Product(); else return value; }
        }
        try
        {
            decimal result = Sum(); Space();
            if (position != text.Length) throw new FormatException("金额算式有多余字符或缺少运算符。");
            return decimal.Round(result, 2, MidpointRounding.AwayFromZero);
        }
        catch (OverflowException) { throw new FormatException("计算结果超出金额范围。"); }
    }
}
