using System.Text.Json;
namespace eShop.ClientApp.Services.Diagnostics;
public sealed record ClientErrorLog(DateTimeOffset Time, string Source, string Message, string Details);
public sealed class ClientErrorLogStore
{
    private const string FallbackKey = "client-errors-fallback";
    private readonly string _path = Path.Combine(FileSystem.AppDataDirectory, "client-errors.json");
    private readonly SemaphoreSlim _gate = new(1, 1);
    public bool Enabled { get => Preferences.Get("diagnostics_enabled", true); set => Preferences.Set("diagnostics_enabled", value); }
    public async Task AddAsync(Exception exception, string source)
    {
        if (!Enabled) return;
        await _gate.WaitAsync();
        try { var entries = await ReadAsync(); entries.Add(new ClientErrorLog(DateTimeOffset.UtcNow, source, exception.Message, exception.ToString())); while (entries.Count > 50) entries.RemoveAt(0); var json = JsonSerializer.Serialize(entries); try { await File.WriteAllTextAsync(_path, json); } catch (Exception error) when (error is IOException or UnauthorizedAccessException) { TryUpdateFallback(() => Preferences.Set(FallbackKey, json)); } }
        finally { _gate.Release(); }
    }
    public Task AddMessageAsync(string message, string source) => AddAsync(new Exception(message), source);
    public async Task<string> ReadAndClearAsync()
    {
        await _gate.WaitAsync();
        try { if (!File.Exists(_path)) return Preferences.Get(FallbackKey, string.Empty); var text = await File.ReadAllTextAsync(_path); File.Delete(_path); Preferences.Remove(FallbackKey); return text; }
        finally { _gate.Release(); }
    }
    private static void TryUpdateFallback(Action update)
    {
        try { update(); }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            System.Diagnostics.Debug.WriteLine(error);
        }
    }
    private async Task<List<ClientErrorLog>> ReadAsync() { if (!File.Exists(_path)) { var fallback = Preferences.Get(FallbackKey, string.Empty); if (string.IsNullOrWhiteSpace(fallback)) return new(); try { return JsonSerializer.Deserialize<List<ClientErrorLog>>(fallback) ?? new(); } catch { return new(); } } try { return JsonSerializer.Deserialize<List<ClientErrorLog>>(await File.ReadAllTextAsync(_path)) ?? new(); } catch { return new(); } }
}
