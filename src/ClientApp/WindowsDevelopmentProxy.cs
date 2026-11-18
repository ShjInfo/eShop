#if DEBUG && WINDOWS
using System.Net;

namespace eShop.ClientApp;

internal sealed class WindowsDevelopmentProxy(IWebProxy systemProxy) : IWebProxy
{
    public ICredentials Credentials
    {
        get => systemProxy.Credentials;
        set => systemProxy.Credentials = value;
    }

    public Uri GetProxy(Uri destination) => destination.IsLoopback ? destination : systemProxy.GetProxy(destination);

    public bool IsBypassed(Uri host) => host.IsLoopback || systemProxy.IsBypassed(host);
}
#endif
