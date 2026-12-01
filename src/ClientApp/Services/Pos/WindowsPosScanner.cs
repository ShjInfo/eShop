#if WINDOWS
using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Text;

namespace eShop.ClientApp.Services.Pos;

/// <summary>Foreground POS-only raw input for the verified QX119 USB scanner.</summary>
internal sealed class WindowsPosScanner : IDisposable
{
    private const nuint SubclassId=0x51583119;
    private readonly IntPtr _window;
    private readonly Func<bool> _canRead;
    private readonly Action<string> _completed;
    private readonly SubclassProc _procedure;
    private readonly Dictionary<IntPtr,bool> _devices=new();
    private readonly PosScannerKeys _keys=new();
    private bool _disposed;

    public WindowsPosScanner(IntPtr window,Func<bool> canRead,Action<string> completed)
    {
        _window=window;_canRead=canRead;_completed=completed;_procedure=ProcessMessage;
        if(!SetWindowSubclass(window,_procedure,SubclassId,0))throw new Win32Exception();
        // Foreground only: no INPUTSINK, no suppression of ordinary keyboard input.
        var devices=new[]{new RawDevice{UsagePage=1,Usage=6,Target=window}};
        if(!RegisterRawInputDevices(devices,1,(uint)Marshal.SizeOf<RawDevice>()))
        {RemoveWindowSubclass(window,_procedure,SubclassId);throw new Win32Exception();}
    }

    public bool SuppressTextSubmit=>_keys.OwnsTextSubmission;
    public void Reset()=>_keys.Reset();

    private IntPtr ProcessMessage(IntPtr window,uint message,nuint wParam,IntPtr lParam,nuint id,nuint data)
    {
        if(message==0x00FF&&!_disposed)
        {
            try{Read(lParam);}
            catch(Exception error)
            {
                Reset();System.Diagnostics.Debug.WriteLine("POS scanner input failed: "+error.GetType().Name);
            }
        }
        return DefSubclassProc(window,message,wParam,lParam);
    }

    private void Read(IntPtr input)
    {
        if(GetForegroundWindow()!=_window||!_canRead()){_keys.DiscardFrame();return;}
        var headerSize=(uint)Marshal.SizeOf<RawHeader>();uint size=0;
        if(GetRawInputData(input,0x10000003,0,ref size,headerSize)==uint.MaxValue||size<headerSize+16||size>4096)return;
        var buffer=Marshal.AllocHGlobal((int)size);
        try
        {
            if(GetRawInputData(input,0x10000003,buffer,ref size,headerSize)!=size)return;
            var header=Marshal.PtrToStructure<RawHeader>(buffer);
            if(header.Type!=1)return;
            var key=Marshal.PtrToStructure<RawKeyboard>(buffer+(int)headerSize);
            if(!IsScanner(header.Device))
            {
                if((key.Flags&1)==0)_keys.Reset(); // A real manual keystroke owns its normal text submission.
                return;
            }
            var result=_keys.Push(key.VKey,(key.Flags&1)!=0,Environment.TickCount64,(GetKeyState(0x14)&1)!=0);
            if(result is not null)_completed(result);
        }
        finally{Marshal.FreeHGlobal(buffer);}
    }

    private bool IsScanner(IntPtr device)
    {
        if(_devices.TryGetValue(device,out var known))return known;
        uint count=0;
        if(GetRawInputDeviceInfo(device,0x20000007,null,ref count)==uint.MaxValue||count is 0 or >4096)return false;
        var name=new StringBuilder((int)count+1);
        if(GetRawInputDeviceInfo(device,0x20000007,name,ref count)==uint.MaxValue)return false;
        return _devices[device]=name.ToString().Contains("VID_0218&PID_0210",StringComparison.OrdinalIgnoreCase);
    }

    public void Dispose()
    {
        if(_disposed)return;_disposed=true;Reset();
        RegisterRawInputDevices([new RawDevice{UsagePage=1,Usage=6,Flags=1}],1,(uint)Marshal.SizeOf<RawDevice>());
        RemoveWindowSubclass(_window,_procedure,SubclassId);
    }

    [UnmanagedFunctionPointer(CallingConvention.Winapi)]
    private delegate IntPtr SubclassProc(IntPtr window,uint message,nuint wParam,IntPtr lParam,nuint id,nuint data);
    [DllImport("comctl32.dll",SetLastError=true)]
    private static extern bool SetWindowSubclass(IntPtr window,SubclassProc procedure,nuint id,nuint data);
    [DllImport("comctl32.dll")]
    private static extern bool RemoveWindowSubclass(IntPtr window,SubclassProc procedure,nuint id);
    [DllImport("comctl32.dll")]
    private static extern IntPtr DefSubclassProc(IntPtr window,uint message,nuint wParam,IntPtr lParam);
    [DllImport("user32.dll",SetLastError=true)]
    private static extern bool RegisterRawInputDevices(RawDevice[] devices,uint count,uint size);
    [DllImport("user32.dll")]
    private static extern uint GetRawInputData(IntPtr input,uint command,IntPtr buffer,ref uint size,uint headerSize);
    [DllImport("user32.dll",CharSet=CharSet.Unicode)]
    private static extern uint GetRawInputDeviceInfo(IntPtr device,uint command,StringBuilder? data,ref uint size);
    [DllImport("user32.dll")]
    private static extern IntPtr GetForegroundWindow();
    [DllImport("user32.dll")]
    private static extern short GetKeyState(int key);
    [StructLayout(LayoutKind.Sequential)]
    private struct RawDevice{public ushort UsagePage,Usage;public uint Flags;public IntPtr Target;}
    [StructLayout(LayoutKind.Sequential)]
    private struct RawHeader{public uint Type,Size;public IntPtr Device,WParam;}
    [StructLayout(LayoutKind.Sequential)]
    private struct RawKeyboard{public ushort MakeCode,Flags,Reserved,VKey;public uint Message,ExtraInformation;}
}
#endif
