#nullable enable
using System.ComponentModel;
using System.Runtime.InteropServices;

namespace eShop.ClientApp.Services.Pos;

internal sealed class WindowsPosPrinter(string printer, IReceiptRenderer renderer) : IReceiptPrinter, IRawDocumentPrinter
{
    internal static string[] InstalledPrinters()
    {
        if(!OperatingSystem.IsWindows())return [];
        EnumPrinters(6,null,4,IntPtr.Zero,0,out var needed,out _);
        if(needed==0)
        {
            var error=Marshal.GetLastWin32Error();if(error is not (0 or 122))throw new Win32Exception(error);
            return [];
        }
        if(needed>16*1024*1024)throw new InvalidOperationException("打印机列表过大，请检查 Windows 打印服务。");
        var buffer=Marshal.AllocHGlobal(checked((int)needed));
        try
        {
            if(!EnumPrinters(6,null,4,buffer,needed,out _,out var count))throw Error();
            var result=new List<string>();var size=Marshal.SizeOf<PrinterInfo4>();
            for(var i=0;i<count;i++)
            {
                var row=Marshal.PtrToStructure<PrinterInfo4>(IntPtr.Add(buffer,checked(i*size)));
                if(Marshal.PtrToStringUni(row.Name) is {Length:>0} name)result.Add(name);
            }
            return result.Distinct(StringComparer.OrdinalIgnoreCase).OrderBy(x=>x).ToArray();
        }
        finally{Marshal.FreeHGlobal(buffer);}
    }

    internal static uint Probe(string name)
    {
        if(!OperatingSystem.IsWindows())throw new InvalidOperationException("此检测仅适用于 Windows 打印队列。");
        if(string.IsNullOrWhiteSpace(name))throw new ArgumentException("请先选择 Windows 打印机。");
        if(!OpenPrinter(name,out var handle,IntPtr.Zero))throw Error();
        try
        {
            GetPrinter(handle,6,IntPtr.Zero,0,out var needed);
            if(needed<sizeof(uint)||needed>16*1024*1024)throw Error();
            var status=Marshal.AllocHGlobal(checked((int)needed));
            try
            {
                if(!GetPrinter(handle,6,status,needed,out _))throw Error();
                return unchecked((uint)Marshal.ReadInt32(status));
            }
            finally{Marshal.FreeHGlobal(status);}
        }
        finally{ClosePrinter(handle);}
    }

    public Task PrintAsync(PosReceipt receipt, CancellationToken ct = default) =>
        SendAsync("POS 小票", renderer.Render(receipt), ct);

    public Task PrintRawAsync(byte[] bytes, CancellationToken ct = default) => SendAsync("进销存单据与标签", bytes, ct);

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

    [StructLayout(LayoutKind.Sequential)]
    private struct PrinterInfo4 {public IntPtr Name;public IntPtr Server;public uint Attributes;}

    [DllImport("winspool.drv",EntryPoint="EnumPrintersW",CharSet=CharSet.Unicode,SetLastError=true)]
    [return:MarshalAs(UnmanagedType.Bool)]
    private static extern bool EnumPrinters(uint flags,string? name,uint level,IntPtr buffer,uint size,out uint needed,out uint count);
    [DllImport("winspool.drv",EntryPoint="GetPrinterW",SetLastError=true)]
    [return:MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetPrinter(IntPtr handle,uint level,IntPtr buffer,uint size,out uint needed);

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
