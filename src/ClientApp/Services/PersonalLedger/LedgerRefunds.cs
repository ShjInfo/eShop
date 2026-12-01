namespace eShop.ClientApp.Services.PersonalLedger;

public static class LedgerRefunds
{
    public static void Validate(IEnumerable<LedgerEntry> source)
    {
        var entries = source.ToArray();
        var byId = entries.ToDictionary(x => x.Id, StringComparer.Ordinal);
        foreach (var group in entries.Where(x => x.Direction == "退款").GroupBy(x => x.RefundOf))
        {
            if (!byId.TryGetValue(group.Key, out var original) || original.Direction != "支出")
                throw new FormatException("退款的原支出缺失或存在同步冲突，请恢复／核对原支出后再统计。");
            if (group.Any(x => x.Currency != original.Currency || x.OccurredAt < original.OccurredAt))
                throw new FormatException("退款币种须与原支出一致，发生时间不能早于原支出。");
            if (group.Sum(x => x.Amount) > original.Amount)
                throw new FormatException($"“{original.Counterparty}”累计退款超过原支出 {original.Currency} {original.Amount:0.00}，请核对重复退款或同步后的并发记录。");
        }
    }

    public static LedgerEntry[] Visible(IEnumerable<LedgerRevision> records) => records.GroupBy(x => x.Id)
        .Where(x => x.Select(y => y.Entry).Distinct().Count() == 1 && x.First().Entry is not null).Select(x => x.First().Entry).ToArray();

    public static decimal Remaining(LedgerEntry original, IEnumerable<LedgerEntry> entries, string exceptId = null) =>
        original.Amount - entries.Where(x => x.Direction == "退款" && x.RefundOf == original.Id && x.Id != exceptId).Sum(x => x.Amount);
}
