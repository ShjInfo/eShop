using eShop.ClientApp.Models.Shops;
using eShop.ClientApp.Services.Shops;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace ClientApp.UnitTests.Services;

[TestClass]
public sealed class LocalMessageStorePathTests
{
    [TestMethod]
    public void SelectsFirstWritableDirectoryAndRemovesProbe()
    {
        using var folder = new FixtureDirectory();
        var resolved = LocalMessageStorePath.Resolve(NullLogger.Instance,
        [
            (() => folder.Root, false),
            (() => throw new AssertFailedException("Later candidate must not be checked."), true)
        ]);

        Assert.IsNotNull(resolved);
        Assert.AreEqual(Path.Combine(folder.Root, "PrivateMessages"), resolved.Root);
        Assert.IsFalse(resolved.IsTemporary);
        Assert.IsEmpty(Directory.GetFileSystemEntries(resolved.Root));
    }

    [TestMethod]
    public async Task DeniedDefaultFallsBackAndNewStoreReadsTheSameDraft()
    {
        using var folder = new FixtureDirectory();
        var blocked = Path.Combine(folder.Root, "blocked");
        File.WriteAllText(blocked, "A file cannot contain the mailbox directory.");
        var fallback = Path.Combine(folder.Root, "cache");
        (Func<string?> Directory, bool IsTemporary)[] candidates =
        [
            (() => throw new UnauthorizedAccessException(), false),
            (() => blocked, false),
            (() => fallback, true)
        ];
        var log = new CapturingLogger();
        var first = LocalMessageStorePath.Resolve(log, candidates);
        Assert.IsNotNull(first);
        Assert.AreEqual(Path.Combine(fallback, "PrivateMessages"), first.Root);
        Assert.IsTrue(first.IsTemporary);
        Assert.IsTrue(log.Messages.Any(x => x.Level == LogLevel.Warning && x.Message.Contains(first.Root)));

        var store = LocalMessageStorePath.CreateStore(first);
        var draft = new SendPlatformMessage(Guid.NewGuid(), "", "回退目录草稿", "", []);
        await store.SaveAsync("owner", "user", new LocalMailbox { Subject = "owner", Draft = draft });

        var reopened = LocalMessageStorePath.CreateStore(LocalMessageStorePath.Resolve(log, candidates));
        Assert.AreEqual(draft.Id, (await reopened.LoadAsync("owner", "user")).Draft.Id);
        Assert.IsNull((await reopened.LoadAsync("different-owner", "user")).Draft);
    }

    [TestMethod]
    public async Task NoWritableDirectoryLogsWarningAndFallsBackToSessionMemory()
    {
        var log = new CapturingLogger();
        var attempts = 0;
        var candidates = Enumerable.Range(0, 4).Select(_ =>
            ((Func<string?>)(() => { attempts++; throw new UnauthorizedAccessException(); }), false));
        var resolved = LocalMessageStorePath.Resolve(log, candidates);
        Assert.IsNull(resolved);
        Assert.AreEqual(4, attempts);
        Assert.HasCount(1, log.Messages.Where(x => x.Level == LogLevel.Warning).ToArray());

        var memory = LocalMessageStorePath.CreateStore(resolved);
        Assert.IsInstanceOfType<MemoryLocalMessageStore>(memory);
        var draft = new SendPlatformMessage(Guid.NewGuid(), "", "仅本次运行", "", []);
        await memory.SaveAsync("owner", "user", new LocalMailbox { Subject = "owner", Draft = draft });
        Assert.AreEqual(draft.Id, (await memory.LoadAsync("owner", "user")).Draft.Id);
        Assert.IsNull((await LocalMessageStorePath.CreateStore(resolved).LoadAsync("owner", "user")).Draft);
    }

    private sealed class FixtureDirectory : IDisposable
    {
        public string Root { get; } = Directory.CreateTempSubdirectory("eshop-mail-path-").FullName;
        public void Dispose()
        {
            var parent = Path.TrimEndingDirectorySeparator(Path.GetFullPath(Path.GetTempPath()));
            if (Path.GetDirectoryName(Root) != parent || !Path.GetFileName(Root).StartsWith("eshop-mail-path-", StringComparison.Ordinal))
                throw new InvalidOperationException("Unexpected fixture directory.");
            Directory.Delete(Root, recursive: true);
        }
    }

    private sealed class CapturingLogger : ILogger
    {
        public List<(LogLevel Level, string Message)> Messages { get; } = [];
        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
        public bool IsEnabled(LogLevel logLevel) => true;
        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception,
            Func<TState, Exception?, string> formatter) => Messages.Add((logLevel, formatter(state, exception)));
    }
}
