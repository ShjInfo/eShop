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
        await _gate.WaitAsync().ConfigureAwait(false);
        try
        {
            static string Limit(string text,int size)=>text.Length<=size?text:text[..size]+" [truncated]";
            var entries=await ReadAsync().ConfigureAwait(false);entries.Add(new ClientErrorLog(DateTimeOffset.UtcNow,Limit(source,1000),Limit(exception.Message,4000),Limit(exception.ToString(),128000)));
            while(entries.Count>50)entries.RemoveAt(0);await SaveAsync(entries).ConfigureAwait(false);
        }
        finally { _gate.Release(); }
    }
    public Task AddMessageAsync(string message, string source) => AddAsync(new Exception(message), source);
    public async Task<string> SnapshotAsync()
    {
        await _gate.WaitAsync().ConfigureAwait(false);
        try
        {
            var rows=(await ReadAsync().ConfigureAwait(false)).Take(5).ToList();if(rows.Count==0)return string.Empty;
            var json=JsonSerializer.Serialize(rows);
            while(json.Length>1_500_000&&rows.Count>1){rows.RemoveAt(rows.Count-1);json=JsonSerializer.Serialize(rows);}
            return json;
        }
        finally{_gate.Release();}
    }
    public async Task AcknowledgeAsync(string report)
    {
        var sent=JsonSerializer.Deserialize<List<ClientErrorLog>>(report)??new();
        await _gate.WaitAsync().ConfigureAwait(false);
        try
        {
            var rows=await ReadAsync().ConfigureAwait(false);rows.RemoveAll(sent.Contains);await SaveAsync(rows).ConfigureAwait(false);
        }
        finally{_gate.Release();}
    }
    public async Task<string> ReadAndClearAsync()
    {
        await _gate.WaitAsync().ConfigureAwait(false);
        try { if (!File.Exists(_path)) return Preferences.Get(FallbackKey, string.Empty); var text = await File.ReadAllTextAsync(_path).ConfigureAwait(false); File.Delete(_path); Preferences.Remove(FallbackKey); return text; }
        finally { _gate.Release(); }
    }
    private async Task SaveAsync(List<ClientErrorLog> rows)
    {
        var json=JsonSerializer.Serialize(rows);
        try
        {
            await File.WriteAllTextAsync(_path, json).ConfigureAwait(false);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            TryUpdateFallback(() => Preferences.Set(FallbackKey, json));
            return;
        }

        if (Preferences.ContainsKey(FallbackKey))
            TryUpdateFallback(() => Preferences.Remove(FallbackKey));
    }

    private static void TryUpdateFallback(Action update)
    {
        try { update(); }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            System.Diagnostics.Debug.WriteLine(error);
        }
    }
    private async Task<List<ClientErrorLog>> ReadAsync()
    {
        var fallback=Preferences.Get(FallbackKey,string.Empty);
        try
        {
            if(!string.IsNullOrWhiteSpace(fallback))return JsonSerializer.Deserialize<List<ClientErrorLog>>(fallback)??new();
            return File.Exists(_path)?JsonSerializer.Deserialize<List<ClientErrorLog>>(await File.ReadAllTextAsync(_path).ConfigureAwait(false))??new():new();
        }
        catch{return new();}
    }
}
