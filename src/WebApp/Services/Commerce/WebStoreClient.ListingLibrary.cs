using eShop.StoreCommerce;

namespace eShop.WebApp.Services.Commerce;

public sealed partial class WebStoreClient
{
    private const string ListingLibraryPath = "api/platform/listing-library";
    internal static string ListingVersionPath(string code, int version) => $"{ListingLibraryPath}/{Uri.EscapeDataString(code)}/{version}";

    public Task<ListingLibraryVersion[]> ListingLibraryAsync() => ReadAsync<ListingLibraryVersion[]>(ListingLibraryPath);
    public Task<ListingLibraryVersion> ListingLibraryVersionAsync(string code, int version) =>
        ReadAsync<ListingLibraryVersion>(ListingVersionPath(code,version));
    public Task<ListingLibraryVersion> CopyListingLibraryVersionAsync(ListingLibraryCopy copy) =>
        WriteAsync<ListingLibraryVersion>(HttpMethod.Post,ListingLibraryPath+"/copy",copy);
    public Task<ListingLibraryVersion> EditListingLibraryVersionAsync(string code,int version,ListingLibraryEdit edit) =>
        WriteAsync<ListingLibraryVersion>(HttpMethod.Put,ListingVersionPath(code,version),edit);
    public Task<ListingLibraryVersion> ChangeListingLibraryVersionAsync(string code,int version,ListingLibraryChange change) =>
        WriteAsync<ListingLibraryVersion>(HttpMethod.Post,ListingVersionPath(code,version)+"/state",change);
    public Task<ListingLibraryVersion> RemoveListingLibraryPhotoAsync(string code,int version,Guid key,long revision) =>
        WriteAsync<ListingLibraryVersion>(HttpMethod.Delete,$"{ListingVersionPath(code,version)}/images/{key:D}?revision={revision}",null);
    public Task<ListingLibraryVersion> SetListingLibraryCoverAsync(string code,int version,Guid key,long revision) =>
        WriteAsync<ListingLibraryVersion>(HttpMethod.Post,$"{ListingVersionPath(code,version)}/images/{key:D}/cover?revision={revision}",null);
    public Task<(byte[] Bytes,string Mime)> ListingLibraryPhotoAsync(string code,int version,Guid key) =>
        ReadMediaAsync($"{ListingVersionPath(code,version)}/images/{key:D}");

    public async Task UploadListingLibraryPhotoAsync(string code,int version,long revision,string name,Stream stream)
    {
        using var request = await RequestAsync(HttpMethod.Post,$"{ListingVersionPath(code,version)}/images?revision={revision}&name={Uri.EscapeDataString(name)}");
        request.Content = new StreamContent(stream);
        using var response = await clients.CreateClient("WebCommerce").SendAsync(request,accessor.HttpContext!.RequestAborted);
        if (!response.IsSuccessStatusCode) throw await ErrorAsync(response,accessor.HttpContext.RequestAborted);
    }
}
