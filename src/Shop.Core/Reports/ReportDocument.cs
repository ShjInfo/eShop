namespace eShop.Shop.API;

internal sealed record ReportDocument(string Title, string Period, DateTimeOffset GeneratedAt,
    string[] Columns, int RowCount, IEnumerable<object?[]> Rows, ReportTotal[] Totals)
{
    internal IEnumerable<object?[]> TableRows()
    {
        foreach (var row in Rows)
            yield return row;

        foreach (var total in Totals)
        {
            var row = new object?[Columns.Length];
            row[0] = $"汇总：{total.Label}";
            row[^1] = total.Amount;
            yield return row;
        }
    }
}

internal sealed record ReportTotal(string Label, decimal Amount);
