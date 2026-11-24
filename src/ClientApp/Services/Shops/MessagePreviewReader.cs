using eShop.ClientApp.Models.Shops;
using eShop.ClientApp.Services.Identity;

namespace eShop.ClientApp.Services.Shops;

public sealed record MessagePreviewRow(PlatformMessage Message,bool IsUnread,string Summary);
public sealed record MessagePreviewSnapshot(CustomerContext.Scope Customer,int Unread,IReadOnlyList<MessagePreviewRow> Rows);

public sealed class MessagePreviewReader(IPlatformMessageService messages,CustomerContext customers)
{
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
        }).OrderByDescending(row=>row.IsUnread).ThenByDescending(row=>row.Message.CreatedOnUtc).Take(3).ToArray();
        return new(customer,unread.Count,recent);
    }
}
