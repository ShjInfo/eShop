using System.Text;
using System.Text.Json;
namespace eShop.ClientApp.Services.Shops;
public sealed partial class ShopRegistrationService
{
    public async Task<string> ContactDiscoveryAsync(string action,string input,CancellationToken ct)
    {
        if(action is not ("settings" or "save" or "start" or "evaluate" or "candidates" or "request" or "contacts"))throw new InvalidOperationException("未知发现操作。");
        var read=action is "settings" or "contacts";
        using var body=read?null:new StringContent(input,Encoding.UTF8,"application/json");
        var result=await SendAsync(read?HttpMethod.Get:HttpMethod.Post,
            action=="contacts"?"/contacts":"/contacts/discovery/"+(action=="save"?"settings":action),body,EShopJsonSerializerContext.Default.JsonElement,ct,"api/messages/chats");
        return result.GetRawText();
    }
}
