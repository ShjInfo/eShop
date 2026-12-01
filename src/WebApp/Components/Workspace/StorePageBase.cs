using eShop.WebApp.Services.Commerce;
using eShop.WebApp.Services.Workspace;
using Microsoft.AspNetCore.Components;

namespace eShop.WebApp.Components.Workspace;

public abstract class StorePageBase : ComponentBase
{
    [Inject] protected WebWorkspaceContext Workspace { get; set; } = null!;
    [Inject] protected WebStoreContext StoreContext { get; set; } = null!;
    [Inject] protected WebStoreClient Store { get; set; } = null!;
    [Inject] protected WebStoreForms Forms { get; set; } = null!;
    [Inject] protected WebStoreCommands Commands { get; set; } = null!;
    [Inject] protected NavigationManager Navigation { get; set; } = null!;
    [CascadingParameter] public HttpContext? HttpContext { get; set; }
    protected WebWorkspace State { get; set; } = new();
    protected WebStoreScope? Scope { get; set; }
    protected string? Error { get; set; }
    protected string? Message { get; set; }
    protected virtual bool AllowHistory => false;
    protected override async Task OnInitializedAsync()
    {
        State = await Workspace.GetAsync();
        if (!State.SignedIn || State.BrowseShop is null) { Error = State.BrowseError; return; }
        await ReadAsync(async () => Scope = await StoreContext.RequireAsync(allowHistory: AllowHistory));
    }
    protected async Task ReadAsync(Func<Task> read)
    {
        try { await read(); }
        catch (WebWorkspaceException failure)
        {
            Error = failure.Message;
            if (HttpContext?.Response.HasStarted == false) HttpContext.Response.StatusCode = (int)failure.Status;
        }
        catch (Exception failure) when (failure is HttpRequestException or TaskCanceledException)
        { Error = "服务暂不可用，请稍后重新加载。"; }
    }
    protected async Task<bool> ChangeAsync(Func<Task> change, string uncertain = "操作结果尚未确认，请刷新核对后再重试。")
    {
        try { await change(); return true; }
        catch (WebWorkspaceException failure) { Message = failure.Message; return false; }
        catch (Exception failure) when (failure is HttpRequestException or TaskCanceledException)
        { Message = uncertain; return false; }
    }
}
