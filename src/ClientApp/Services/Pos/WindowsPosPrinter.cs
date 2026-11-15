#nullable enable
using System.ComponentModel;
using System.Runtime.InteropServices;

namespace eShop.ClientApp.Services.Pos;

internal sealed class WindowsPosPrinter(string printer, IReceiptRenderer renderer) : IReceiptPrinter
{
    public Task PrintAsync(PosReceipt receipt, CancellationToken ct = default) =>
        SendAsync("POS 小票", renderer.Render(receipt), ct);

    public Task OpenDrawerAsync(CashDrawerReason reason, CancellationToken ct = default) =>
        SendAsync($"POS 钱箱 {reason}", EscPosReceiptRenderer.OpenCashDrawer(), ct);

    private Task SendAsync(string title, byte[] bytes, CancellationToken ct)
    {
        if (!OperatingSystem.IsWindows())
            throw new InvalidOperationException("RAW 小票打印只在 Windows 上可用。");
        if (string.IsNullOrWhiteSpace(printer))
            throw new ArgumentException("请先填写 Windows 打印机名称。");

        return Task.Run(() =>
        {
            ct.ThrowIfCancellationRequested();
            if (!OpenPrinter(printer, out var handle, IntPtr.Zero))
                throw Error();
            try
            {
                var document = new Document { Name = title, DataType = "RAW" };
                if (StartDocPrinter(handle, 1, ref document) == 0)
                    throw Error();
                var complete = false;
                try
                {
                    if (!StartPagePrinter(handle))
                        throw Error();
                    if (!WritePrinter(handle, bytes, bytes.Length, out var written) || written != bytes.Length)
                        throw Error();
                    if (!EndPagePrinter(handle) || !EndDocPrinter(handle))
                        throw Error();
                    complete = true;
                }
                finally
                {
                    if (!complete)
                        AbortPrinter(handle);
                }
            }
            finally { ClosePrinter(handle); }
        }, ct);
    }

    private static Win32Exception Error() => new(Marshal.GetLastWin32Error());

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct Document
    {
        public string Name;
        public string? OutputFile;
        public string DataType;
    }

    [DllImport("winspool.drv", EntryPoint = "OpenPrinterW", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool OpenPrinter(string name, out IntPtr handle, IntPtr defaults);
    [DllImport("winspool.drv", EntryPoint = "StartDocPrinterW", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern uint StartDocPrinter(IntPtr handle, uint level, ref Document document);
    [DllImport("winspool.drv", SetLastError = true)]
    private static extern bool StartPagePrinter(IntPtr handle);
    [DllImport("winspool.drv", SetLastError = true)]
    private static extern bool WritePrinter(IntPtr handle, byte[] bytes, int size, out int written);
    [DllImport("winspool.drv", SetLastError = true)]
    private static extern bool EndPagePrinter(IntPtr handle);
    [DllImport("winspool.drv", SetLastError = true)]
    private static extern bool EndDocPrinter(IntPtr handle);
    [DllImport("winspool.drv")]
    private static extern bool AbortPrinter(IntPtr handle);
    [DllImport("winspool.drv")]
    private static extern bool ClosePrinter(IntPtr handle);
}
