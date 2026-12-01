using System.Net;

namespace eShop.ClientApp.Services.Shops;

public sealed class MessageDeliveryException(HttpStatusCode statusCode,string message):InvalidOperationException(message)
{
    public HttpStatusCode StatusCode{get;}=statusCode;
}
