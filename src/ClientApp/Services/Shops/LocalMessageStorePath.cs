using Microsoft.Extensions.Logging;

namespace eShop.ClientApp.Services.Shops;

public static class LocalMessageStorePath
{
    public sealed record ResolvedPath(string Root, bool IsTemporary);

    public static ResolvedPath? Resolve(ILogger logger) => Resolve(logger,
    [
        (() => FileSystem.AppDataDirectory, false),
        (() => Subdirectory(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData)), false),
        (() => FileSystem.CacheDirectory, true),
        (() => Subdirectory(Path.GetTempPath()), true)
    ]);

    public static ResolvedPath? Resolve(ILogger logger, IEnumerable<(Func<string?> Directory, bool IsTemporary)> candidates)
    {
        B3RuntimeDiagnostics.RecordEnvironment();
        var index = 0;
        foreach (var (directory, isTemporary) in candidates)
        {
            index++;
            string? root = null;
            try
            {
                var parent = directory();
                if (string.IsNullOrWhiteSpace(parent))
                {
                    B3RuntimeDiagnostics.RecordCandidate(index, null);
                    continue;
                }

                root = Path.GetFullPath(Path.Combine(parent, "PrivateMessages"));
                B3RuntimeDiagnostics.RecordCandidate(index, root);
                Probe(root);
                if (isTemporary)
                    logger.LogWarning("Local mailbox uses a temporary directory: {Root}", root);
                else
                    logger.LogInformation("Local mailbox root: {Root}", root);
                B3RuntimeDiagnostics.RecordResolution(root);
                return new(root, isTemporary);
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException or System.Security.SecurityException or ArgumentException or NotSupportedException)
            {
                B3RuntimeDiagnostics.RecordCandidateFailure(index, root, error);
                logger.LogDebug("Local mailbox candidate {Root} failed the write probe ({ErrorType}, {HResult})",
                    root, error.GetType().Name, error.HResult);
            }
        }

        B3RuntimeDiagnostics.RecordResolution(null);
        logger.LogWarning("No writable local mailbox directory. Mail is retained in memory until the app exits.");
        return null;
    }

    public static ILocalMessageStore CreateStore(ResolvedPath? path) => path is null
        ? new MemoryLocalMessageStore()
        : new LocalMessageStore(path.Root, path.IsTemporary);

    private static string? Subdirectory(string parent) =>
        string.IsNullOrWhiteSpace(parent) ? null : Path.Combine(parent, "eShop");

    private static void Probe(string root)
    {
        // Mailboxes write inside both an account folder and a stable subject folder.
        var probe = Path.Combine(root, ".probe-" + Guid.NewGuid().ToString("N"));
        var subject = Path.Combine(probe, "subject");
        var file = Path.Combine(subject, "mailbox.tmp");
        var saved = Path.Combine(subject, "mailbox.probe");
        try
        {
            Directory.CreateDirectory(subject);
            File.WriteAllBytes(file, [1]);
            File.Move(file, saved);
            File.Delete(saved);
        }
        finally
        {
            if (File.Exists(file)) File.Delete(file);
            if (File.Exists(saved)) File.Delete(saved);
            if (Directory.Exists(subject)) Directory.Delete(subject);
            if (Directory.Exists(probe)) Directory.Delete(probe);
        }
    }
}
