using Microsoft.Maui.Networking;

namespace eShop.ClientApp.Services.Pos;

// Connectivity is advisory. An unavailable OS probe must not prevent POS navigation or backend requests.
internal sealed class PosNetworkMonitor(IConnectivity connectivity, Action<Exception>? unavailable = null)
{
    private EventHandler<ConnectivityChangedEventArgs>? _handler;
    private bool _probeUnavailable;
    public NetworkAccess Access
    {
        get
        {
            if (_probeUnavailable) return NetworkAccess.Unknown;
            try { return connectivity.NetworkAccess; }
            catch (Exception error) when (Unavailable(error))
            { _probeUnavailable = true; unavailable?.Invoke(error); return NetworkAccess.Unknown; }
        }
    }
    public bool IsOffline => Access == NetworkAccess.None;
    public void Start(EventHandler<ConnectivityChangedEventArgs> handler)
    {
        if (_handler == handler) return;
        Stop();
        _probeUnavailable = false;
        _handler = handler;
        try { connectivity.ConnectivityChanged += handler; }
        catch (Exception error) when (Unavailable(error))
        {
            _probeUnavailable = true;
            unavailable?.Invoke(error);
            // Some implementations attach the managed handler before starting the native listener.
            Stop();
        }
    }
    public void Stop()
    {
        var handler = _handler;
        _handler = null;
        if (handler is null) return;
        try { connectivity.ConnectivityChanged -= handler; }
        catch (Exception error) when (Unavailable(error)) { unavailable?.Invoke(error); }
    }
    private static bool Unavailable(Exception error) => error is UnauthorizedAccessException
        or System.Security.SecurityException or NotSupportedException
        || error is System.Runtime.InteropServices.COMException { HResult: unchecked((int)0x80070005) };
}
