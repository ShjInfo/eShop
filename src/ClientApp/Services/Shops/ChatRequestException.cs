using System.Net;
namespace eShop.ClientApp.Services.Shops;
public sealed class ChatRequestException(HttpStatusCode status,string message):InvalidOperationException(message)
{
    public HttpStatusCode Status{get;}=status;
}
