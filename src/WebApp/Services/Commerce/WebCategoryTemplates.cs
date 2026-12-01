using System.Net.Http.Json;
namespace eShop.WebApp.Services.Commerce;
public sealed record WebCategoryTemplate(int Id,string Type,int? ParentId,int DisplayOrder,int? NavigationRow=null,int? NavigationColumn=null,string? NavigationIcon=null);
public static class WebCategoryTemplates
{
    public static async Task<WebCategoryTemplate[]> ReadAsync(IHttpClientFactory clients)=>
        await clients.CreateClient("WebTemplateCatalog").GetFromJsonAsync<WebCategoryTemplate[]>("api/catalog/catalogtypes?api-version=2.0")??[];
    public static string Path(WebCategoryTemplate item,IReadOnlyDictionary<int,WebCategoryTemplate> byId)
    {
        var names=new List<string>();var seen=new HashSet<int>();var current=item;
        while(seen.Add(current.Id)){
            names.Insert(0,current.Type);
            if(current.ParentId is not {} parent||!byId.TryGetValue(parent,out var next))break;
            current=next;
        }
        return string.Join(" / ",names);
    }
}
