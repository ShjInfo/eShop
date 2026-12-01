namespace eShop.ClientApp.Services.PersonalLedger;

public sealed record LedgerRevision(string Id, LedgerEntry Entry, Dictionary<string, long> Clock);
public sealed record LedgerSyncState(int Format, List<LedgerRevision> Records)
{
    public const int CurrentFormat = 1;
    public void Validate()
    {
        if (Format != CurrentFormat || Records is null || Records.Count > 100000)
            throw new FormatException("同步数据版本或大小不受支持。");
        foreach (var record in Records)
        {
            if (record is null || string.IsNullOrWhiteSpace(record.Id) || record.Id.Length > 128 ||
                record.Clock is null || record.Clock.Count is < 1 or > 128 ||
                record.Clock.Any(x => string.IsNullOrWhiteSpace(x.Key) || x.Key.Length > 64 || x.Value is < 1 or > long.MaxValue - 1) ||
                record.Entry is not null && record.Entry.Id != record.Id)
                throw new FormatException("同步数据中的流水版本无效。");
            record.Entry?.Validate();
        }
    }
}

public sealed record LedgerConflict(string Id, LedgerRevision[] Versions);
public sealed record LedgerMergeResult(int Changed, int Conflicts);

public static class LedgerSyncMerge
{
    public static List<LedgerRevision> Merge(IEnumerable<LedgerRevision> left, IEnumerable<LedgerRevision> right)
    {
        var result = new List<LedgerRevision>();
        foreach (var group in left.Concat(right).GroupBy(x => x.Id, StringComparer.Ordinal))
        {
            // Keep individual causal events even when their values match: joining clocks here could erase a third concurrent edit.
            var versions = group.Select(x => x with { Clock = Join([x.Clock]) })
                .DistinctBy(x => System.Text.Json.JsonSerializer.Serialize(x)).ToArray();
            result.AddRange(versions.Where(candidate => !versions.Any(other => !ReferenceEquals(candidate, other) && Dominates(other.Clock, candidate.Clock))));
        }
        return result.OrderBy(x => x.Id, StringComparer.Ordinal).ThenBy(x => System.Text.Json.JsonSerializer.Serialize(x.Entry), StringComparer.Ordinal)
            .ThenBy(x => System.Text.Json.JsonSerializer.Serialize(x.Clock), StringComparer.Ordinal).ToList();
    }

    private static bool Dominates(Dictionary<string, long> left, Dictionary<string, long> right) =>
        right.All(x => left.GetValueOrDefault(x.Key) >= x.Value) && left.Any(x => x.Value > right.GetValueOrDefault(x.Key));

    public static Dictionary<string, long> Join(IEnumerable<Dictionary<string, long>> clocks) => clocks.SelectMany(x => x)
        .GroupBy(x => x.Key, StringComparer.Ordinal).OrderBy(x => x.Key, StringComparer.Ordinal).ToDictionary(x => x.Key, x => x.Max(y => y.Value), StringComparer.Ordinal);
}
