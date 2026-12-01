using System.Net.WebSockets;
using System.Security.Cryptography;
using System.Text.Json;
using System.Threading.Channels;

namespace eShop.ClientApp.Services.PersonalLedger;

public sealed class LedgerRelaySession(LedgerStore store, string owner, byte[] key,
    Func<CancellationToken, Task<WebSocket>> connect, Func<bool> isCurrent, LedgerPhotoStore photos = null) : IAsyncDisposable
{
    private readonly CancellationTokenSource _life = new();
    private readonly Channel<bool> _signals = Channel.CreateBounded<bool>(new BoundedChannelOptions(1) { FullMode = BoundedChannelFullMode.DropOldest });
    private Task _work;
    private WebSocket _socket;
    public event Action<string> Status;
    public event Action<LedgerMergeResult> Received;
    public event Action PhotoReceived;
    public void Start()
    {
        if (_work is not null) return;
        LedgerStore.Changed += StoreChanged;
        _work = RunAsync();
    }
    private void StoreChanged(string changedOwner) { if (changedOwner == owner) _signals.Writer.TryWrite(false); }
    public void Refresh() => _signals.Writer.TryWrite(true);

    private async Task RunAsync()
    {
        while (!_life.IsCancellationRequested && isCurrent())
        {
            try
            {
                Status?.Invoke("正在连接平台中转…");
                using var socket = await connect(_life.Token);
                _socket = socket;
                Status?.Invoke("已连接平台中转 · 密文缓存最多 1 小时");
                using var link = CancellationTokenSource.CreateLinkedTokenSource(_life.Token);
                var sending = SendLoopAsync(socket, link.Token);
                Refresh();
                var receiving = ReceiveLoopAsync(socket, link.Token);
                try { await await Task.WhenAny(sending, receiving); }
                finally
                {
                    link.Cancel(); socket.Abort();
                    try { await Task.WhenAll(sending, receiving); } catch (Exception) { /* The first completion above carries the failure. */ }
                }
            }
            catch (OperationCanceledException) when (_life.IsCancellationRequested) { break; }
            catch (Exception ex) when (ex is WebSocketException or HttpRequestException or IOException or OperationCanceledException)
            { Status?.Invoke("中转连接已断开，本机记账可继续；正在重连…"); }
            catch (Exception ex) when (ex is CryptographicException or FormatException or JsonException or InvalidOperationException)
            { Status?.Invoke("同步已暂停：密钥、数据格式或账号不匹配。请检查同步设置。原账本已保留。"); break; }
            finally { _socket = null; }
            try { await Task.Delay(TimeSpan.FromSeconds(5), _life.Token); }
            catch (OperationCanceledException) { break; }
        }
    }

    private async Task SendLoopAsync(WebSocket socket, CancellationToken ct)
    {
        byte[] lastHash = [];
        var sentPhotos = new HashSet<string>();
        while (await _signals.Reader.WaitToReadAsync(ct))
        {
            bool force = false;
            await Task.Delay(750, ct); // Coalesce import batches and peer greetings, and bound relay traffic.
            while (_signals.Reader.TryRead(out bool next)) force |= next;
            if (!isCurrent()) return;
            var state = await store.SnapshotAsync(owner);
            var hash = SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(state));
            if (!force && hash.AsSpan().SequenceEqual(lastHash)) continue;
            var encrypted = LedgerSyncCrypto.Encrypt(state, key);
            if (!isCurrent()) return;
            await socket.SendAsync(new ArraySegment<byte>(encrypted), WebSocketMessageType.Binary, true, ct);
            lastHash = hash;
            Status?.Invoke("已发送本机密文 · 平台最多缓存 1 小时");
            if (photos is not null)
            {
                foreach (var attachment in state.Records.Where(x => x.Entry is not null).SelectMany(x => x.Entry.Attachments).DistinctBy(x => x.Hash))
                {
                    if (!isCurrent()) return;
                    if ((!force && sentPhotos.Contains(attachment.Hash)) || !photos.Exists(owner, attachment)) continue;
                    await Task.Delay(750, ct);
                    var photo = await photos.ReadAsync(owner, attachment);
                    var packet = LedgerSyncCrypto.EncryptPhoto(photo, key);
                    if (!isCurrent()) return;
                    await socket.SendAsync(new ArraySegment<byte>(packet), WebSocketMessageType.Binary, true, ct);
                    sentPhotos.Add(attachment.Hash);
                }
            }
        }
    }

    private async Task ReceiveLoopAsync(WebSocket socket, CancellationToken ct)
    {
        byte[] buffer = new byte[65536];
        while (!ct.IsCancellationRequested && isCurrent())
        {
            using var packet = new MemoryStream();
            WebSocketReceiveResult frame;
            do
            {
                frame = await socket.ReceiveAsync(new ArraySegment<byte>(buffer), ct);
                if (frame.MessageType == WebSocketMessageType.Close) return;
                if (packet.Length + frame.Count > LedgerSyncCrypto.MaxPacketBytes) throw new FormatException("同步包过大。");
                packet.Write(buffer, 0, frame.Count);
            } while (!frame.EndOfMessage);
            if (!isCurrent()) return;
            if (frame.MessageType == WebSocketMessageType.Text) { Refresh(); continue; }
            if (photos is not null && packet.Length >= 5 && packet.GetBuffer().AsSpan(0, 5).SequenceEqual("ESHA1"u8))
            {
                var photo = LedgerSyncCrypto.DecryptPhoto(packet.ToArray(), key);
                if (!isCurrent()) return;
                await photos.SaveAsync(owner, photo);
                if (isCurrent()) PhotoReceived?.Invoke();
                continue;
            }
            var incoming = LedgerSyncCrypto.Decrypt(packet.ToArray(), key);
            if (!isCurrent()) return;
            var result = await store.MergeAsync(owner, incoming);
            if (isCurrent()) Received?.Invoke(result);
        }
    }

    public async ValueTask DisposeAsync()
    {
        LedgerStore.Changed -= StoreChanged;
        _life.Cancel(); _socket?.Abort();
        if (_work is not null) try { await _work; } catch (OperationCanceledException) { }
        _life.Dispose(); CryptographicOperations.ZeroMemory(key);
    }
}
