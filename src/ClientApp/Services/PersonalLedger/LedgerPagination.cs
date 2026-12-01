namespace eShop.ClientApp.Services.PersonalLedger;

public sealed class LedgerPagination<T>(int pageSize = 30)
{
    private T[] _items = [];
    private readonly int _pageSize = pageSize > 0 ? pageSize : throw new ArgumentOutOfRangeException(nameof(pageSize));
    public int LoadedCount { get; private set; }
    public int TotalCount => _items.Length;
    public bool HasMore => LoadedCount < TotalCount;
    public void Reset(IEnumerable<T> items) { _items = items.ToArray(); LoadedCount = 0; }
    public T[] Next()
    {
        var result = _items.Skip(LoadedCount).Take(_pageSize).ToArray(); LoadedCount += result.Length; return result;
    }
}
