#nullable enable
using System.Net;
using System.Net.Sockets;

namespace eShop.ClientApp.Services.Pos;

internal sealed class TcpPosPrinter(PosHardwareOptions options,IReceiptRenderer renderer):IReceiptPrinter,IRawDocumentPrinter
{
    public async Task PrintAsync(PosReceipt receipt,CancellationToken ct=default)
    {
        var bytes=renderer.Render(receipt);
        await SendAsync(bytes,ct);
    }

    internal Task ProbeAsync(CancellationToken ct)=>SendAsync(null,ct);
    public Task PrintRawAsync(byte[] bytes,CancellationToken ct=default)=>SendAsync(bytes,ct);

    private async Task SendAsync(byte[]? bytes,CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        options.Validate();
        using var timeout=CancellationTokenSource.CreateLinkedTokenSource(ct);timeout.CancelAfter(TimeSpan.FromSeconds(8));
        using var client=new TcpClient();
        try
        {
            await client.ConnectAsync(IPAddress.Parse(options.NetworkAddress!),options.NetworkPort,timeout.Token);
            if(bytes is not null){await client.GetStream().WriteAsync(bytes,timeout.Token);await client.GetStream().FlushAsync(timeout.Token);}
        }
        catch(OperationCanceledException) when(!ct.IsCancellationRequested){throw new TimeoutException("打印机连接或发送超时，请检查同一 Wi-Fi 网络及打印机地址；不会自动重打。");}
        catch(SocketException error){throw new IOException("无法连接打印机或发送中断，请检查同一 Wi-Fi 网络、打印机 IP 与端口；不会自动重打。",error);}
    }

    public Task OpenDrawerAsync(CashDrawerReason reason,CancellationToken ct=default)=>
        throw new NotSupportedException("手机无线打印不操作钱箱。");
}
