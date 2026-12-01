using System.Net.WebSockets;
using System.Text;
using Microsoft.Extensions.Hosting;

namespace eShop.Identity.API.Services;

public sealed class LedgerRelayHub(LedgerRelayCache cache) : BackgroundService
{
    private sealed record Peer(string Account, string Room, string Device, WebSocket Socket)
    {
        public SemaphoreSlim SendGate { get; } = new(1, 1);
    }
    private readonly object _gate = new();
    private readonly HashSet<Peer> _peers = [];
    private readonly SemaphoreSlim _receiveSlots = new(cache.Limits.MaxConcurrentReceives, cache.Limits.MaxConcurrentReceives);

    public async Task RunAsync(string account, string room, string device, WebSocket socket,
        Func<CancellationToken, Task<bool>> authorized, CancellationToken ct)
    {
        var peer = new Peer(account, room, device, socket);
        lock (_gate)
        {
            if (_peers.Count >= cache.Limits.MaxConnections || _peers.Count(x => x.Account == account) >= 8) { Abort(socket); return; }
            _peers.Add(peer);
        }
        using var life = CancellationTokenSource.CreateLinkedTokenSource(ct);
        life.CancelAfter(TimeSpan.FromMinutes(10)); // Reconnect with a freshly authenticated token, even when idle.
        var check = RecheckAsync(authorized, socket, life);
        try
        {
            foreach (var packet in cache.Read(account, room, device)) await SendAsync(peer, packet, WebSocketMessageType.Binary, life.Token);
            await NotifyPeersAsync(account, room, life.Token);
            var buffer = new byte[65536];
            var nextAllowed = DateTimeOffset.MinValue;
            while (!life.IsCancellationRequested && socket.State == WebSocketState.Open)
            {
                // Wait for the first fragment without reserving a large receive budget for idle connections.
                var first = await socket.ReceiveAsync(new ArraySegment<byte>(buffer), life.Token);
                if (first.MessageType == WebSocketMessageType.Close) return;
                if (first.MessageType != WebSocketMessageType.Binary) throw new InvalidDataException();
                using var receive = CancellationTokenSource.CreateLinkedTokenSource(life.Token);
                receive.CancelAfter(TimeSpan.FromSeconds(20));
                await _receiveSlots.WaitAsync(receive.Token);
                try
                {
                using var packet = new MemoryStream();
                packet.Write(buffer, 0, first.Count);
                WebSocketReceiveResult received;
                received = first;
                while (!received.EndOfMessage)
                {
                    received = await socket.ReceiveAsync(new ArraySegment<byte>(buffer), receive.Token);
                    if (received.MessageType == WebSocketMessageType.Close) return;
                    if (received.MessageType != WebSocketMessageType.Binary || packet.Length + received.Count > LedgerRelayCache.MaxPacketBytes)
                        throw new InvalidDataException();
                    packet.Write(buffer, 0, received.Count);
                }
                if (DateTimeOffset.UtcNow < nextAllowed) throw new InvalidDataException();
                nextAllowed = DateTimeOffset.UtcNow.AddMilliseconds(500);
                var bytes = packet.ToArray();
                if (!cache.Put(account, room, device, bytes)) throw new InvalidDataException();
                Peer[] targets;
                lock (_gate) targets = _peers.Where(x => x != peer && x.Account == account && x.Room == room).ToArray();
                await Task.WhenAll(targets.Select(x => SendAsync(x, bytes, WebSocketMessageType.Binary, life.Token)));
                }
                finally { _receiveSlots.Release(); }
            }
        }
        catch (Exception error) when (error is WebSocketException or OperationCanceledException or InvalidDataException or IOException or ObjectDisposedException) { }
        finally
        {
            life.Cancel(); Abort(socket);
            lock (_gate) _peers.Remove(peer);
            await check;
            using var notify = new CancellationTokenSource(TimeSpan.FromSeconds(3));
            await NotifyPeersAsync(account, room, notify.Token);
        }
    }

    private async Task NotifyPeersAsync(string account, string room, CancellationToken ct)
    {
        Peer[] targets;
        lock (_gate) targets = _peers.Where(x => x.Account == account && x.Room == room).ToArray();
        await Task.WhenAll(targets.Select(x => SendAsync(x, Encoding.UTF8.GetBytes($"peers:{targets.Length}"), WebSocketMessageType.Text, ct)));
    }
    private static async Task SendAsync(Peer peer, byte[] bytes, WebSocketMessageType type, CancellationToken ct)
    {
        using var send = CancellationTokenSource.CreateLinkedTokenSource(ct);
        send.CancelAfter(TimeSpan.FromSeconds(10));
        bool entered = false;
        try
        {
            await peer.SendGate.WaitAsync(send.Token); entered = true;
            if (peer.Socket.State == WebSocketState.Open) await peer.Socket.SendAsync(new ArraySegment<byte>(bytes), type, true, send.Token);
        }
        catch (Exception error) when (error is WebSocketException or IOException or OperationCanceledException or ObjectDisposedException) { Abort(peer.Socket); }
        finally { if (entered) peer.SendGate.Release(); }
    }
    private static async Task RecheckAsync(Func<CancellationToken, Task<bool>> authorized, WebSocket socket, CancellationTokenSource life)
    {
        try
        {
            using var timer = new PeriodicTimer(TimeSpan.FromSeconds(30));
            while (await timer.WaitForNextTickAsync(life.Token))
                if (!await authorized(life.Token)) { life.Cancel(); Abort(socket); return; }
        }
        catch (Exception) { life.Cancel(); Abort(socket); }
    }
    private static void Abort(WebSocket socket) { try { socket.Abort(); } catch (ObjectDisposedException) { } }
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(30));
        try { while (await timer.WaitForNextTickAsync(stoppingToken)) cache.Sweep(); }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { }
    }
}
