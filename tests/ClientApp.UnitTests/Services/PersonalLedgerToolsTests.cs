using eShop.ClientApp.Services.PersonalLedger;

namespace ClientApp.UnitTests.Services;

[TestClass]
public sealed class PersonalLedgerToolsTests
{
    private static string Root() { var path = Path.Combine(AppContext.BaseDirectory, "ledger-tools-tests", Guid.NewGuid().ToString("N")); Directory.CreateDirectory(path); return path; }

    [TestMethod]
    public async Task FullEncryptedBackupRestoresPhotosRefundsConflictsAndDeletionClocks()
    {
        var root = Root(); var source = new LedgerStore(Path.Combine(root, "source")); var photos = new LedgerPhotoStore(Path.Combine(root, "photos"));
        const string owner = "same-account-env"; const string password = "a-long-independent-backup-password";
        var attachment = await photos.AddAsync(owner, new MemoryStream(new byte[] { 255, 216, 255, 1, 2, 3, 4, 5, 6 }), "原始凭据.jpg");
        var original = new LedgerEntry { Amount = 100, OccurredAt = new(2026, 1, 1), Attachments = [attachment] };
        var refund = new LedgerEntry { Amount = 20, Direction = "退款", RefundOf = original.Id, OccurredAt = new(2026, 2, 1) };
        var deleted = new LedgerEntry { Amount = 9 };
        await source.AddAsync(owner, [original, refund, deleted]); await source.DeleteAsync(owner, deleted.Id);
        var snapshot = await source.SnapshotAsync(owner);
        await source.MergeAsync(owner, new(1, [new("conflict", new LedgerEntry { Id = "conflict", Amount = 1 }, new() { ["a"] = 1 }), new("conflict", new LedgerEntry { Id = "conflict", Amount = 2 }, new() { ["b"] = 1 })]));
        var categories = new LedgerCategorySettings(["自定义分类", "餐饮"]);
        var encrypted = await LedgerBackup.CreateAsync(owner, password, source, photos, categories);
        Assert.IsTrue(encrypted.AsSpan(0, 6).SequenceEqual("ESHLB1"u8));
        var preview = LedgerBackup.Open(owner, password, encrypted);
        Assert.AreEqual(2, preview.Entries); Assert.AreEqual(1, preview.Deleted); Assert.AreEqual(1, preview.Conflicts); Assert.HasCount(1, preview.Photos);
        CollectionAssert.AreEqual(categories.Favorites, preview.Manifest.Categories.Favorites);
        var target = new LedgerStore(Path.Combine(root, "target")); var targetPhotos = new LedgerPhotoStore(Path.Combine(root, "targetPhotos"));
        await LedgerBackup.RestoreAsync(owner, preview, target, targetPhotos);
        Assert.HasCount(1, await target.ConflictsAsync(owner));
        CollectionAssert.AreEqual((await photos.ReadAsync(owner, attachment)).Bytes, (await targetPhotos.ReadAsync(owner, attachment)).Bytes);
        Assert.AreEqual(original.Id, (await target.ReadAsync(owner)).Single(x => x.Direction == "退款").RefundOf);
        await target.SaveAsync(owner, original with { Amount = 150 });
        await LedgerBackup.RestoreAsync(owner, preview, target, targetPhotos);
        Assert.AreEqual(150m, (await target.ReadAsync(owner)).Single(x => x.Id == original.Id).Amount);
        await target.DeleteAsync(owner, refund.Id); await target.DeleteAsync(owner, original.Id);
        await LedgerBackup.RestoreAsync(owner, preview, target, targetPhotos);
        Assert.IsFalse((await target.ReadAsync(owner)).Any(x => x.Id == original.Id || x.Id == refund.Id));
        Assert.AreEqual(0, await target.AddAsync(owner, [deleted]));
        Assert.ThrowsExactly<FormatException>(() => LedgerBackup.Open(owner, "wrong-password-long", encrypted));
        Assert.ThrowsExactly<FormatException>(() => LedgerBackup.Open("another-account", password, encrypted));
        encrypted[^1] ^= 1;
        Assert.ThrowsExactly<FormatException>(() => LedgerBackup.Open(owner, password, encrypted));
    }

    [TestMethod]
    public async Task MissingPhotoCannotProduceApparentlyCompleteBackup()
    {
        var root = Root(); var store = new LedgerStore(root);
        var photo = LedgerPhotoStore.Prepare(new byte[] { 255, 216, 255, 0, 0, 0, 0, 0 }, "missing.jpg");
        await store.AddAsync("owner", [new LedgerEntry { Amount = 1, Attachments = [photo.Attachment] }]);
        await Assert.ThrowsExactlyAsync<FormatException>(() => LedgerBackup.CreateAsync("owner", "valid-long-password", store, new LedgerPhotoStore(Path.Combine(root, "photos")), LedgerCategorySettings.Default));
    }

    [TestMethod]
    public async Task RefundsAreCappedLocallyAndConcurrentOverRefundIsRetainedForReview()
    {
        var root = Root(); var store = new LedgerStore(root); const string owner = "owner";
        var original = new LedgerEntry { Amount = 100, Category = "购物", OccurredAt = new(2026, 1, 1) };
        var refund = new LedgerEntry { Amount = 60, Direction = "退款", RefundOf = original.Id, OccurredAt = new(2026, 2, 1) };
        await store.AddAsync(owner, [original, refund]);
        var another = refund with { Id = "second", Amount = 50 };
        await Assert.ThrowsExactlyAsync<FormatException>(() => store.AddAsync(owner, [another]));
        await Assert.ThrowsExactlyAsync<FormatException>(() => store.DeleteAsync(owner, original.Id));
        Assert.HasCount(2, await store.ReadAsync(owner));
        var report = LedgerStatistics.Create(await store.ReadAsync(owner), new(2026, 2, 1), new(2026, 2, 28), LedgerPeriod.Month);
        Assert.AreEqual(0m, report.Totals.Single().Income); Assert.AreEqual(-60m, report.Totals.Single().Expense); Assert.AreEqual(60m, report.Totals.Single().Refund);
        Assert.AreEqual("购物", report.ByCategory.Single().Label);
        await store.MergeAsync(owner, new(1, [new(another.Id, another, new() { ["offline-device"] = 1 })]));
        Assert.HasCount(3, await store.ReadAsync(owner));
        Assert.ThrowsExactly<FormatException>(() => LedgerStatistics.Create(store.ReadAsync(owner).GetAwaiter().GetResult(), new(2026, 1, 1), new(2026, 3, 1), LedgerPeriod.Day));
        await store.SaveAsync(owner, another with { Amount = 40 });
        LedgerRefunds.Validate(await store.ReadAsync(owner));
        var all = LedgerStatistics.Create(await store.ReadAsync(owner), new(2026, 1, 1), new(2026, 3, 1), LedgerPeriod.Day);
        Assert.AreEqual(0m, all.Totals.Single().Expense);
        var csv = LedgerImporter.Export(await store.ReadAsync(owner));
        var imported = await LedgerImporter.ReadAsync(new MemoryStream(System.Text.Encoding.UTF8.GetBytes(csv)), "backup.csv");
        Assert.AreEqual(original.Id, imported.Entries.Single(x => x.Id == another.Id).RefundOf);
    }

    [TestMethod]
    public async Task PrivacyLockPersistsThrottlingAndRequiresOldPasswordForChanges()
    {
        string saved = null; DateTime now = new(2026, 11, 24, 0, 0, 0, DateTimeKind.Utc);
        LedgerPrivacy Session() => new(() => Task.FromResult(saved), value => { saved = value; return Task.CompletedTask; }, () => now);
        var privacy = Session(); await privacy.InitializeAsync(); Assert.IsFalse(privacy.IsLocked);
        await privacy.ConfigureAsync("", "test-password"); privacy.Lock();
        Assert.ThrowsExactly<InvalidOperationException>(() => privacy.Check());
        for (int i = 0; i < 5; i++) await Assert.ThrowsExactlyAsync<InvalidOperationException>(() => privacy.UnlockAsync("wrong"));
        privacy = Session(); await privacy.InitializeAsync();
        await Assert.ThrowsExactlyAsync<InvalidOperationException>(() => privacy.UnlockAsync("test-password"));
        now = now.AddSeconds(31); await privacy.UnlockAsync("test-password"); privacy.Check();
        await Assert.ThrowsExactlyAsync<InvalidOperationException>(() => privacy.ConfigureAsync("wrong", "changed-password"));
        await privacy.ConfigureAsync("test-password", "changed-password"); privacy.Lock();
        await Assert.ThrowsExactlyAsync<InvalidOperationException>(() => privacy.UnlockAsync("test-password"));
        await privacy.UnlockAsync("changed-password");
        await privacy.ConfigureAsync("changed-password", ""); privacy.Lock(); Assert.IsFalse(privacy.IsLocked);
    }

    [TestMethod]
    public async Task BackgroundLockCannotBeUndoneByAnEarlierPendingUnlock()
    {
        string saved = null; bool hold = false;
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var privacy = new LedgerPrivacy(() => Task.FromResult(saved), async value =>
        { if (hold) { entered.TrySetResult(); await release.Task; } saved = value; });
        await privacy.ConfigureAsync("", "private-password"); privacy.Lock(); hold = true;
        var unlocking = privacy.UnlockAsync("private-password"); await entered.Task;
        privacy.Lock(); release.TrySetResult();
        await Assert.ThrowsExactlyAsync<InvalidOperationException>(() => unlocking);
        Assert.IsTrue(privacy.IsLocked);
    }

    [TestMethod]
    public async Task CategoriesPreserveCustomOrderAndRejectInvalidFavorites()
    {
        var store = new LedgerCategoryStore(Root()); var desired = new LedgerCategorySettings(["旅行", "餐饮"]);
        await store.SaveAsync("owner", desired); CollectionAssert.AreEqual(desired.Favorites, (await store.ReadAsync("owner")).Favorites);
        Assert.IsFalse((await store.ReadAsync("other")).Favorites.Contains("旅行"));
        Assert.ThrowsExactly<FormatException>(() => new LedgerCategorySettings(["重复", "重复"]).Validate());
        Assert.ThrowsExactly<FormatException>(() => new LedgerCategorySettings([" "]).Validate());
        var suggestions = desired.Suggestions([new LedgerEntry { Amount = 1, Category = "最近使用" }]);
        CollectionAssert.AreEqual(new[] { "旅行", "餐饮", "最近使用" }, suggestions);
    }
}
