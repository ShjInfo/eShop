using System.Text.Json;

namespace eShop.ClientApp.Services.PersonalLedger;

public sealed class LedgerStore(string directory)
{
    private static readonly SemaphoreSlim Gate = new(1, 1);
    public static event Action<string> Changed;
    private string FileFor(string owner) => Path.Combine(directory, LedgerEntry.Key("ledger-v1", owner) + ".json");
    private sealed record Document(int Format, string Replica, List<LedgerRevision> Records);

    public Task<List<LedgerEntry>> ReadAsync(string owner) => WithAsync(owner, false, doc =>
        doc.Records.GroupBy(x => x.Id).Where(x => x.Select(y => y.Entry).Distinct().Count() == 1 && x.First().Entry is not null).Select(x => x.First().Entry).ToList());

    public Task<LedgerConflict[]> ConflictsAsync(string owner) => WithAsync(owner, false, doc =>
        doc.Records.GroupBy(x => x.Id).Where(x => x.Select(y => y.Entry).Distinct().Count() > 1).Select(x => new LedgerConflict(x.Key, x.ToArray())).ToArray());

    public Task<LedgerSyncState> SnapshotAsync(string owner) => WithAsync(owner, true, doc => new LedgerSyncState(LedgerSyncState.CurrentFormat, doc.Records), false, false);
    public Task<string> ReplicaAsync(string owner) => WithAsync(owner, true, doc => doc.Replica, false, false);
    public Task<LedgerRevision[]> RevisionsAsync(string owner, string id) => WithAsync(owner, false, doc => doc.Records.Where(x => x.Id == id).ToArray());

    public Task<int> AddAsync(string owner, IEnumerable<LedgerEntry> incoming)
    {
        var entries = incoming.ToArray();
        foreach (var entry in entries) entry.Validate();
        return WithAsync(owner, true, doc =>
        {
            var ids = doc.Records.Select(x => x.Id).ToHashSet(StringComparer.Ordinal);
            var added = entries.Where(x => ids.Add(x.Id)).ToArray();
            foreach (var entry in added) WriteRevision(doc, entry.Id, entry);
            return added.Length;
        });
    }

    public Task<int> DeleteAsync(string owner, string id) => WithAsync(owner, true, doc =>
    {
        if (!doc.Records.Any(x => x.Id == id && x.Entry is not null)) return 0;
        WriteRevision(doc, id, null); return 1;
    });

    public Task<int> SaveAsync(string owner, LedgerEntry entry)
    {
        entry.Validate();
        return WithAsync(owner, true, doc => { WriteRevision(doc, entry.Id, entry); return 1; });
    }

    public Task<int> SaveObservedAsync(string owner, string id, LedgerEntry entry, LedgerRevision[] observed)
    {
        entry?.Validate();
        if (entry is not null && entry.Id != id || observed.Any(x => x.Id != id)) throw new FormatException("流水编号不一致。");
        return WithAsync(owner, true, doc =>
        {
            var clock = LedgerSyncMerge.Join(observed.Select(x => x.Clock));
            clock[doc.Replica] = checked(doc.Records.Where(x => x.Id == id).Select(x => x.Clock.GetValueOrDefault(doc.Replica)).DefaultIfEmpty().Max() + 1);
            var merged = LedgerSyncMerge.Merge(doc.Records, [new LedgerRevision(id, entry, clock)]);
            doc.Records.Clear(); doc.Records.AddRange(merged);
            return 1;
        });
    }

    public Task<LedgerMergeResult> MergeAsync(string owner, LedgerSyncState incoming)
    {
        incoming.Validate();
        return WithAsync(owner, true, doc =>
        {
            var merged = LedgerSyncMerge.Merge(doc.Records, incoming.Records);
            new LedgerSyncState(LedgerSyncState.CurrentFormat, merged).Validate();
            var before = doc.Records.GroupBy(x => x.Id).ToDictionary(x => x.Key, x => JsonSerializer.Serialize(x));
            int changed = merged.GroupBy(x => x.Id).Count(x => !before.TryGetValue(x.Key, out var old) || old != JsonSerializer.Serialize(x));
            doc.Records.Clear(); doc.Records.AddRange(merged);
            return new LedgerMergeResult(changed, merged.GroupBy(x => x.Id).Count(x => x.Select(y => y.Entry).Distinct().Count() > 1));
        }, validateRelations: false);
    }

    public Task<int> ResolveAsync(string owner, LedgerConflict expected, LedgerRevision chosen) => WithAsync(owner, true, doc =>
    {
        var current = doc.Records.Where(x => x.Id == expected.Id).ToArray();
        if (!expected.Versions.Contains(chosen) || current.Length != expected.Versions.Length ||
            current.Any(x => !expected.Versions.Any(y => SameRevision(x, y))))
            throw new InvalidOperationException("流水在其他设备又有变化，请刷新后重新选择。");
        WriteRevision(doc, expected.Id, chosen.Entry); return 1;
    });

    private static bool SameRevision(LedgerRevision left, LedgerRevision right) => left.Id == right.Id && left.Entry == right.Entry &&
        left.Clock.Count == right.Clock.Count && left.Clock.All(x => right.Clock.GetValueOrDefault(x.Key) == x.Value);

    private static void WriteRevision(Document doc, string id, LedgerEntry entry)
    {
        var clock = LedgerSyncMerge.Join(doc.Records.Where(x => x.Id == id).Select(x => x.Clock));
        clock[doc.Replica] = checked(clock.GetValueOrDefault(doc.Replica) + 1);
        doc.Records.RemoveAll(x => x.Id == id);
        doc.Records.Add(new(id, entry, clock));
    }

    private async Task<Document> ReadCoreAsync(string owner)
    {
        var path = FileFor(owner);
        if (!File.Exists(path)) return new(2, Guid.NewGuid().ToString("N"), []);
        var json = await File.ReadAllTextAsync(path);
        using var root = JsonDocument.Parse(json);
        if (root.RootElement.ValueKind == JsonValueKind.Array)
        {
            var legacy = JsonSerializer.Deserialize<List<LedgerEntry>>(json) ?? throw new InvalidDataException("账本无法读取。");
            foreach (var entry in legacy) entry.Validate();
            return new(2, Guid.NewGuid().ToString("N"), legacy.Select(x => new LedgerRevision(x.Id, x, new() { ["legacy"] = 1 })).ToList());
        }
        var doc = JsonSerializer.Deserialize<Document>(json) ?? throw new InvalidDataException("账本无法读取。");
        if (doc.Format != 2 || !Guid.TryParseExact(doc.Replica, "N", out _)) throw new InvalidDataException("账本版本无法读取。");
        new LedgerSyncState(LedgerSyncState.CurrentFormat, doc.Records).Validate();
        return doc;
    }

    private async Task<T> WithAsync<T>(string owner, bool save, Func<Document, T> action, bool notify = true, bool validateRelations = true)
    {
        if (string.IsNullOrWhiteSpace(owner)) throw new InvalidOperationException("请先登录。");
        await Gate.WaitAsync();
        bool changed = false;
        try
        {
            var doc = await ReadCoreAsync(owner);
            var before = notify ? JsonSerializer.Serialize(doc) : "";
            var result = action(doc);
            if (save)
            {
                new LedgerSyncState(LedgerSyncState.CurrentFormat, doc.Records).Validate();
                if (validateRelations) LedgerRefunds.Validate(LedgerRefunds.Visible(doc.Records));
                Directory.CreateDirectory(directory);
                var path = FileFor(owner);
                await File.WriteAllTextAsync(path + ".tmp", JsonSerializer.Serialize(doc));
                File.Move(path + ".tmp", path, true);
                changed = notify && before != JsonSerializer.Serialize(doc);
            }
            return result;
        }
        finally { Gate.Release(); if (changed) Changed?.Invoke(owner); }
    }
}
