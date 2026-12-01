using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using eShop.ClientApp.Services.Pos;

namespace ClientApp.UnitTests.Services.Pos;

[TestClass]
public sealed class PosWirelessPrinterTests
{
    public TestContext TestContext{get;set;}=null!;

    [TestMethod]
    public async Task WifiSendsOneCompleteEscPosReceiptAndProbeSendsNoPrintData()
    {
        var ct=TestContext.CancellationToken;
        var listener=new TcpListener(IPAddress.Loopback,0);listener.Start();
        try
        {
            var options=new PosHardwareOptions("Network","东为测试机",80,"Fake","GBK","127.0.0.1",((IPEndPoint)listener.LocalEndpoint).Port);
            var receipt=PosHardwareTestReceipt.Create("隔离测试店","手机收银员",DateTimeOffset.UtcNow);
            var renderer=new EscPosReceiptRenderer(options);var printer=new TcpPosPrinter(options,renderer);
            var receiving=Receive();
            await printer.PrintAsync(receipt,ct);
            CollectionAssert.AreEqual(renderer.Render(receipt),await receiving);
            var probing=Receive();await printer.ProbeAsync(ct);Assert.IsEmpty(await probing);
            await Assert.ThrowsExactlyAsync<NotSupportedException>(()=>printer.OpenDrawerAsync(CashDrawerReason.Test,ct));

            async Task<byte[]> Receive()
            {
                using var client=await listener.AcceptTcpClientAsync(ct);using var bytes=new MemoryStream();
                await client.GetStream().CopyToAsync(bytes,ct);return bytes.ToArray();
            }
        }
        finally{listener.Stop();}
    }

    [TestMethod]
    public void WirelessEndpointsMustBeExplicitAndValid()
    {
        var valid=new PosHardwareOptions("Network","东为",80,"Fake","GBK","192.168.1.80",9100);
        valid.Validate();
        Assert.ThrowsExactly<ArgumentException>(()=>(valid with{NetworkAddress="https://example.com"}).Validate());
        Assert.ThrowsExactly<ArgumentException>(()=>(valid with{NetworkPort=0}).Validate());
        Assert.ThrowsExactly<ArgumentException>(()=>(valid with{NetworkPort=65536}).Validate());
        Assert.ThrowsExactly<ArgumentException>(()=>(valid with{ReceiptAdapter="Bluetooth",BluetoothAddress=""}).Validate());
        (valid with{ReceiptAdapter="Bluetooth",BluetoothAddress="12:34:56:78:9A:BC"}).Validate();
    }

    [TestMethod]
    public void SavedWirelessOptionsRoundTripAndLegacyWindowsSettingsStillLoad()
    {
        foreach(var adapter in new[]{"Network","Bluetooth"})
        {
            var saved=new PosHardwareOptions(adapter,"东为",58,"Fake","GBK","192.168.1.80",9100,"12:34:56:78:9A:BC");
            var restored=JsonSerializer.Deserialize<PosHardwareOptions>(JsonSerializer.Serialize(saved));
            Assert.IsNotNull(restored);restored.Validate();Assert.AreEqual(saved,restored);
        }
        var legacy=JsonSerializer.Deserialize<PosHardwareOptions>("""{"ReceiptAdapter":"WindowsSpooler","PrinterName":"旧队列","PaperWidth":80,"DrawerAdapter":"PrinterPulse","EncodingName":"GBK"}""");
        Assert.IsNotNull(legacy);legacy.Validate();Assert.AreEqual(9100,legacy.NetworkPort);
        Assert.IsNull(legacy.NetworkAddress);Assert.IsNull(legacy.BluetoothAddress);
        Assert.AreEqual(ReceiptAdapter.WindowsSpooler,legacy.Receipt);
    }

    [TestMethod]
    public async Task CancelledWirelessPrintDoesNotConnect()
    {
        var listener=new TcpListener(IPAddress.Loopback,0);listener.Start();
        try
        {
            var options=new PosHardwareOptions("Network","东为",58,"Fake","GBK","127.0.0.1",((IPEndPoint)listener.LocalEndpoint).Port);
            var printer=new TcpPosPrinter(options,new EscPosReceiptRenderer(options));
            using var cancelled=new CancellationTokenSource();cancelled.Cancel();
            await Assert.ThrowsExactlyAsync<OperationCanceledException>(()=>printer.ProbeAsync(cancelled.Token));
            Assert.IsFalse(listener.Pending());
        }
        finally{listener.Stop();}
    }
}
