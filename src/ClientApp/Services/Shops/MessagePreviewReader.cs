using eShop.ClientApp.Models.Shops;
using eShop.ClientApp.Services.Identity;

namespace eShop.ClientApp.Services.Shops;

public sealed record MessagePreviewRow(PlatformMessage Message,bool IsUnread,string Summary);
public sealed record MessagePreviewSnapshot(CustomerContext.Scope Customer,int Unread,IReadOnlyList<MessagePreviewRow> Rows);

public sealed class MessagePreviewReader(IPlatformMessageService messages,CustomerContext customers)
{
    public async Task<int> MarkReadAsync(MessagePreviewSnapshot snapshot, Guid thread, CancellationToken ct)
    {
        if (!customers.IsCurrent(snapshot.Customer) || !snapshot.Customer.IsAuthenticated ||
            !snapshot.Rows.Any(row => row.Message.ThreadId == thread))
            throw new InvalidOperationException("账号或通知已变化，请重新打开通知。");
        var unread = await messages.ReadMessageThreadAsync(thread, ct);
        ct.ThrowIfCancellationRequested();
        if (!customers.IsCurrent(snapshot.Customer)) throw new OperationCanceledException("账号已切换。");
        customers.TrySetUnreadCount(snapshot.Customer, unread.Count);
        return unread.Count;
    }
    public async Task<MessagePreviewSnapshot> ReadAsync(CancellationToken ct)
    {
        var customer=customers.Current.Scope;
        if(!customer.IsAuthenticated)return new(customer,0,[]);
        var rows=await messages.GetMessagesAsync(ct);
        ct.ThrowIfCancellationRequested();
        if(!customers.IsCurrent(customer))throw new OperationCanceledException("账号已切换。");
        var unread=await messages.GetUnreadMessageCountAsync(ct);
        ct.ThrowIfCancellationRequested();
        if(!customers.IsCurrent(customer))throw new OperationCanceledException("账号已切换。");
        var recent=rows.Where(row=>row.IsIncoming).GroupBy(row=>row.ThreadId).Select(group=>
        {
            var last=group.OrderByDescending(row=>row.CreatedOnUtc).First();
            var text=(last.Text??"").Replace('\r',' ').Replace('\n',' ');
            return new MessagePreviewRow(last,group.Any(row=>!row.IsRead),text.Length>70?text[..70]+"…":text);
        }).OrderByDescending(row=>row.Message.CreatedOnUtc).ThenBy(row=>row.Message.ThreadId).ToArray();
        return new(customer,unread.Count,recent);
    }
}

public sealed class MessagePreviewCursor
{
    private MessagePreviewRow[] _rows = [];
    public bool OnlyUnread { get; private set; }
    public int Index { get; private set; }
    public MessagePreviewRow[] Visible => _rows.Where(row => !OnlyUnread || row.IsUnread).ToArray();
    public MessagePreviewRow Current => Visible.ElementAtOrDefault(Index);
    public bool CanPrevious => Index > 0;
    public bool CanNext => Index + 1 < Visible.Length;
    public void Replace(IEnumerable<MessagePreviewRow> rows)
    {
        var current = Current?.Message.ThreadId;
        _rows = rows.OrderByDescending(row => row.Message.CreatedOnUtc).ThenBy(row => row.Message.ThreadId).ToArray();
        var found = Array.FindIndex(Visible, row => row.Message.ThreadId == current);
        Index = found >= 0 ? found : 0;
    }
    public void Filter(bool onlyUnread) { OnlyUnread = onlyUnread; Index = 0; }
    public void Move(int direction) => Index = Math.Clamp(Index + direction, 0, Math.Max(0, Visible.Length - 1));
    public void MarkRead(Guid thread)
    {
        _rows = _rows.Select(row => row.Message.ThreadId == thread ? row with { IsUnread = false } : row).ToArray();
        Index = Math.Min(Index, Math.Max(0, Visible.Length - 1));
    }
    public bool HasNew(IEnumerable<MessagePreviewRow> rows) => rows.Any(row =>
        !_rows.Any(old => old.Message.Id == row.Message.Id && old.Message.CreatedOnUtc == row.Message.CreatedOnUtc));
}
