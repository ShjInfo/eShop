using System.Security.Cryptography;

namespace eShop.ClientApp.Services.Updates;

internal sealed class UpdateDownloader(HttpClient http)
{
    internal async Task<string> DownloadAsync(UpdateRelease release, string path, IProgress<double> progress,
        CancellationToken cancellationToken)
    {
        var directory = Path.GetDirectoryName(path)!;
        var partial = Path.GetExtension(path) == ".apk"
            ? Path.Combine(Path.GetDirectoryName(directory)!, "eshop-update.apk.part")
            : path + ".part";
        Directory.CreateDirectory(directory);
        File.Delete(partial);
        try
        {
            if (File.Exists(path))
            {
                if (new FileInfo(path).Length == release.Size)
                {
                    await using var existing = File.OpenRead(path);
                    var existingHash = await SHA256.HashDataAsync(existing, cancellationToken);
                    if (Matches(existingHash, release.Sha256))
                    {
                        progress?.Report(1);
                        return path;
                    }
                }
                File.Delete(path);
            }

            progress?.Report(0);
            using var headerTimeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            headerTimeout.CancelAfter(TimeSpan.FromSeconds(30));
            using var response = await http.GetAsync(release.Package, HttpCompletionOption.ResponseHeadersRead, headerTimeout.Token);
            response.EnsureSuccessStatusCode();
            if (response.Content.Headers.ContentLength is long length && length != release.Size)
                throw new InvalidDataException("更新包大小与清单不符，请重试。");

            await using var input = await response.Content.ReadAsStreamAsync(cancellationToken);
            using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
            var buffer = new byte[128 * 1024];
            long received = 0;
            var lastPercent = 0;
            await using (var output = new FileStream(partial, FileMode.CreateNew, FileAccess.Write, FileShare.None, buffer.Length, true))
            {
                using var stall = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
                while (true)
                {
                    stall.CancelAfter(TimeSpan.FromSeconds(30));
                    var count = await input.ReadAsync(buffer, stall.Token);
                    if (count == 0) break;
                    received += count;
                    if (received > release.Size)
                        throw new InvalidDataException("更新包大小与清单不符，请重试。");
                    await output.WriteAsync(buffer.AsMemory(0, count), cancellationToken);
                    hash.AppendData(buffer, 0, count);
                    var percent = (int)Math.Min(99, received * 100d / release.Size);
                    if (percent > lastPercent)
                    {
                        lastPercent = percent;
                        progress?.Report(percent / 100d);
                    }
                }
            }
            if (received != release.Size || !Matches(hash.GetHashAndReset(), release.Sha256))
                throw new InvalidDataException("更新包大小或 SHA-256 校验失败，请重试。");

            cancellationToken.ThrowIfCancellationRequested();
            File.Move(partial, path);
            progress?.Report(1);
            return path;
        }
        finally { File.Delete(partial); }
    }

    private static bool Matches(byte[] hash, string expected) =>
        Convert.ToHexString(hash).Equals(expected, StringComparison.OrdinalIgnoreCase);
}
