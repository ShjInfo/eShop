using System.Net.WebSockets;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.TestHost;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using eShop.Identity.API.Services;
using Microsoft.Extensions.Logging;

namespace Identity.UnitTests;

[TestClass]
public sealed class PersonalLedgerRelayTransportTests
{
    [TestMethod]
    public async Task RelayForwardsWithoutChangingCiphertextAndReplaysToALaterDevice()
    {
        var cache = new LedgerRelayCache(TimeProvider.System, new());
        using var hub = new LedgerRelayHub(cache);
        var builder = WebApplication.CreateBuilder();
        builder.WebHost.UseTestServer(); builder.Logging.ClearProviders();
        await using var app = builder.Build();
            app.UseWebSockets();
            // Test fixture identities stand in for the production controller's authenticated subject.
            static Task<bool> Authorized(CancellationToken token) => Task.FromResult(true);
            async Task RelayRequestAsync(HttpContext context)
            {
                using var socket = await context.WebSockets.AcceptWebSocketAsync();
                await hub.RunAsync(context.Request.Query["account"].ToString(), "room", context.Request.Query["device"].ToString(), socket,
                    Authorized, context.RequestAborted);
            }
            app.Run(RelayRequestAsync);
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        await app.StartAsync(timeout.Token);
        var host = app.GetTestServer();
        using var first = await host.CreateWebSocketClient().ConnectAsync(new Uri("ws://localhost/?account=a&device=first"), timeout.Token);
        var encrypted = Enumerable.Range(0, 96).Select(x => (byte)x).ToArray();
        await first.SendAsync(new ArraySegment<byte>(encrypted), WebSocketMessageType.Binary, true, timeout.Token);
        // Receiving a peer greeting flushes the handshake; cache publication itself is awaited below without a fixed sleep.
        while (cache.CachedBytes == 0) await Task.Delay(10, timeout.Token);
        first.Abort();
        using var later = await host.CreateWebSocketClient().ConnectAsync(new Uri("ws://localhost/?account=a&device=later"), timeout.Token);
        CollectionAssert.AreEqual(encrypted, await BinaryAsync(later, timeout.Token));
        Assert.IsEmpty(cache.Read("another-account", "room", "other"));
        var updated = encrypted.Select(x => (byte)(x ^ 42)).ToArray();
        await later.SendAsync(new ArraySegment<byte>(updated), WebSocketMessageType.Binary, true, timeout.Token);
        using var third = await host.CreateWebSocketClient().ConnectAsync(new Uri("ws://localhost/?account=a&device=third"), timeout.Token);
        bool sawUpdated = false;
        while (!sawUpdated) sawUpdated = (await BinaryAsync(third, timeout.Token)).SequenceEqual(updated);
        later.Abort(); third.Abort();
    }

    private static async Task<byte[]> BinaryAsync(WebSocket socket, CancellationToken ct)
    {
        var buffer = new byte[1024];
        while (true)
        {
            using var packet = new MemoryStream(); WebSocketReceiveResult part;
            do
            {
                part = await socket.ReceiveAsync(new ArraySegment<byte>(buffer), ct);
                if (part.MessageType == WebSocketMessageType.Close) throw new InvalidOperationException("Relay unexpectedly closed.");
                packet.Write(buffer, 0, part.Count);
            } while (!part.EndOfMessage);
            if (part.MessageType == WebSocketMessageType.Binary) return packet.ToArray();
        }
    }
}
