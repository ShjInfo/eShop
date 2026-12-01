using System.Security.Cryptography;
using System.Text.Json;
using eShop.ClientApp.Services.PersonalLedger;

namespace ClientApp.UnitTests.Services;

[TestClass]
public sealed class PersonalLedgerSyncTests
{
    private static string DirectoryForTest() => Path.Combine(AppContext.BaseDirectory, "ledger-sync-test-" + Guid.NewGuid().ToString("N"));

    [TestMethod]
    public async Task OfflineChangesMergeAndDeletedRowsCannotBeResurrectedByOldSnapshots()
    {
        var root = DirectoryForTest();
        try
        {
            var a = new LedgerStore(Path.Combine(root, "a")); var b = new LedgerStore(Path.Combine(root, "b"));
            var entry = new LedgerEntry { Amount = 10 };
            await a.AddAsync("owner", [entry]);
            var original = await a.SnapshotAsync("owner");
            await b.MergeAsync("owner", original);
            await b.DeleteAsync("owner", entry.Id);
            await a.MergeAsync("owner", await b.SnapshotAsync("owner"));
            await a.MergeAsync("owner", original);
            Assert.IsEmpty(await a.ReadAsync("owner"));
            Assert.AreEqual(0, await a.AddAsync("owner", [entry]));
            Assert.IsEmpty(await a.ConflictsAsync("owner"));
        }
        finally { if (Directory.Exists(root)) Directory.Delete(root, true); }
    }

    [TestMethod]
    public async Task ConcurrentEditAndDeleteRequireExplicitResolutionAndResolutionPropagates()
    {
        var root = DirectoryForTest();
        try
        {
            var a = new LedgerStore(Path.Combine(root, "a")); var b = new LedgerStore(Path.Combine(root, "b"));
            var entry = new LedgerEntry { Amount = 10 };
            await a.AddAsync("owner", [entry]); await b.MergeAsync("owner", await a.SnapshotAsync("owner"));
            var observed = await a.RevisionsAsync("owner", entry.Id);
            await b.DeleteAsync("owner", entry.Id);
            await a.MergeAsync("owner", await b.SnapshotAsync("owner"));
            await a.SaveObservedAsync("owner", entry.Id, entry with { Amount = 20 }, observed);
            Assert.IsEmpty(await a.ReadAsync("owner"));
            var conflict = (await a.ConflictsAsync("owner")).Single();
            Assert.HasCount(2, conflict.Versions);
            await a.ResolveAsync("owner", conflict, conflict.Versions.Single(x => x.Entry is not null));
            await b.MergeAsync("owner", await a.SnapshotAsync("owner"));
            Assert.AreEqual(20m, (await b.ReadAsync("owner")).Single().Amount);
            Assert.IsEmpty(await b.ConflictsAsync("owner"));
            await Assert.ThrowsExactlyAsync<InvalidOperationException>(() => a.ResolveAsync("owner", conflict, conflict.Versions[0]));
        }
        finally { if (Directory.Exists(root)) Directory.Delete(root, true); }
    }

    [TestMethod]
    public void MergeIsCommutativeAssociativeAndIdempotentWithoutInventingCausality()
    {
        var entry = new LedgerEntry { Id = "one", Amount = 10 };
        LedgerRevision[] a = [new("one", entry, new() { ["a"] = 2 })];
        LedgerRevision[] b = [new("one", entry, new() { ["b"] = 2 })];
        LedgerRevision[] c = [new("one", entry with { Amount = 20 }, new() { ["a"] = 1, ["b"] = 1 })];
        string Serialize(IEnumerable<LedgerRevision> records) => JsonSerializer.Serialize(records);
        var combined = LedgerSyncMerge.Merge(LedgerSyncMerge.Merge(a, b), c);
        Assert.HasCount(3, combined); // Two equal values must not fabricate a clock that suppresses the third edit.
        Assert.AreEqual(Serialize(combined), Serialize(LedgerSyncMerge.Merge(a, LedgerSyncMerge.Merge(b, c))));
        Assert.AreEqual(Serialize(combined), Serialize(LedgerSyncMerge.Merge(c, LedgerSyncMerge.Merge(b, a))));
        Assert.AreEqual(Serialize(combined), Serialize(LedgerSyncMerge.Merge(combined, combined)));
    }

    [TestMethod]
    public void EncryptionBindsAccountDetectsTamperingAndDoesNotExposeLedgerText()
    {
        var code = LedgerSyncCrypto.CreatePairingKey();
        var key = LedgerSyncCrypto.Key(code, "account-a");
        var entry = new LedgerEntry { Amount = 10, Note = "sensitive-unique-ledger-text" };
        var state = new LedgerSyncState(1, [new(entry.Id, entry, new() { ["a"] = 1 })]);
        var packet = LedgerSyncCrypto.Encrypt(state, key);
        Assert.IsFalse(System.Text.Encoding.UTF8.GetString(packet).Contains(entry.Note));
        Assert.AreEqual(entry, LedgerSyncCrypto.Decrypt(packet, key).Records.Single().Entry);
        Assert.ThrowsExactly<AuthenticationTagMismatchException>(() => LedgerSyncCrypto.Decrypt(packet, LedgerSyncCrypto.Key(code, "account-b")));
        packet[^1] ^= 1;
        Assert.ThrowsExactly<AuthenticationTagMismatchException>(() => LedgerSyncCrypto.Decrypt(packet, key));
        Assert.ThrowsExactly<FormatException>(() => LedgerSyncCrypto.Key("weak", "account-a"));
    }

    [TestMethod]
    public async Task LegacyFilesUpgradeWithoutChangingTransactionIds()
    {
        var root = DirectoryForTest(); Directory.CreateDirectory(root);
        try
        {
            var entry = new LedgerEntry { Amount = 10 };
            var path = Path.Combine(root, LedgerEntry.Key("ledger-v1", "owner") + ".json");
            await File.WriteAllTextAsync(path, JsonSerializer.Serialize(new[] { entry }));
            var store = new LedgerStore(root);
            var first = await store.ReplicaAsync("owner");
            Assert.AreEqual(first, await new LedgerStore(root).ReplicaAsync("owner"));
            Assert.AreEqual(entry, (await store.ReadAsync("owner")).Single());
        }
        finally { Directory.Delete(root, true); }
    }
}
