namespace eShop.ClientApp.Services.Navigation;

internal sealed class BackNavigationOperation(Func<Task<bool>> mayLeave, Func<Task> navigate)
{
    private int _running;
    internal async Task<bool> ExecuteAsync()
    {
        if (Interlocked.CompareExchange(ref _running, 1, 0) != 0) return false;
        try
        {
            if (!await mayLeave()) return false;
            await navigate(); return true;
        }
        finally { Interlocked.Exchange(ref _running, 0); }
    }
}
