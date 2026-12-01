using System.Reflection;
using eShop.ClientApp.Models.Shops;
using eShop.ClientApp.Services.Identity;
using eShop.ClientApp.Services.Shops;

namespace ClientApp.UnitTests.Services;

[TestClass]
public class MessagePreviewTests
{
    [TestMethod]
    public async Task PreviewGroupsIncomingThreadsAndNeverMarksRead()
    {
        var customers=new CustomerContext();customers.TrySetIdentity(customers.Current.Scope,new(){UserId="a",PreferredUsername="a"});
        var service=DispatchProxy.Create<IPlatformMessageService,Backend>();var backend=(Backend)(object)service;
        var now=DateTime.UtcNow;var thread=Guid.NewGuid();
        backend.Rows=[new(Guid.NewGuid(),thread,null,"较早未读","正文","甲",false,true,now.AddMinutes(-2)),
            new(Guid.NewGuid(),thread,null,"最新回复",new string('文',100),"甲",true,true,now),
            new(Guid.NewGuid(),Guid.NewGuid(),null,"发件","不要作为收件显示","我",false,false,now.AddMinutes(1))];
        for(var i=0;i<3;i++)backend.Rows.Add(new(Guid.NewGuid(),Guid.NewGuid(),null,"已读"+i,"摘要","乙",true,true,now.AddMinutes(-i-1)));
        var reader=new MessagePreviewReader(service,customers);
        var snapshot=await reader.ReadAsync(CancellationToken.None);
        Assert.HasCount(4,snapshot.Rows);Assert.AreEqual(1,snapshot.Unread);
        Assert.AreEqual(thread,snapshot.Rows[0].Message.ThreadId);Assert.IsTrue(snapshot.Rows[0].IsUnread);
        Assert.AreEqual(71,snapshot.Rows[0].Summary.Length);
        Assert.IsTrue(snapshot.Rows.All(row=>row.Message.IsIncoming));Assert.AreEqual(0,backend.Writes);
    }
    [TestMethod]
    public async Task GuestDoesNotReadAndLateOldAccountResultsAreRejected()
    {
        var customers=new CustomerContext();var service=DispatchProxy.Create<IPlatformMessageService,Backend>();var backend=(Backend)(object)service;
        var reader=new MessagePreviewReader(service,customers);
        Assert.IsEmpty((await reader.ReadAsync(CancellationToken.None)).Rows);Assert.AreEqual(0,backend.Reads);
        customers.TrySetIdentity(customers.Current.Scope,new(){UserId="a",PreferredUsername="a"});
        backend.Delayed=new(TaskCreationOptions.RunContinuationsAsynchronously);
        var late=reader.ReadAsync(CancellationToken.None);
        customers.TrySetIdentity(customers.Current.Scope,new(){UserId="b",PreferredUsername="b"});
        backend.Delayed.SetResult([]);
        await Assert.ThrowsAsync<OperationCanceledException>(()=>late);
        Assert.AreEqual(1,backend.Reads);Assert.AreEqual(0,backend.Writes);
    }
    [TestMethod]
    public async Task ExplicitReadUsesListedThreadAndRejectsPreviousAccount()
    {
        var customers = new CustomerContext();
        customers.TrySetIdentity(customers.Current.Scope, new() { UserId = "a", PreferredUsername = "a" });
        var service = DispatchProxy.Create<IPlatformMessageService, Backend>();
        var backend = (Backend)(object)service;
        var thread = Guid.NewGuid();
        backend.Rows = [new(Guid.NewGuid(), thread, null, "通知", "摘要", "甲", false, true, DateTime.UtcNow)];
        var reader = new MessagePreviewReader(service, customers);
        var snapshot = await reader.ReadAsync(CancellationToken.None);
        await Assert.ThrowsAsync<InvalidOperationException>(() => reader.MarkReadAsync(snapshot, Guid.NewGuid(), CancellationToken.None));
        Assert.AreEqual(0, backend.Writes);
        Assert.AreEqual(0, await reader.MarkReadAsync(snapshot, thread, CancellationToken.None));
        Assert.IsTrue(backend.Rows[0].IsRead);
        Assert.AreEqual(1, backend.Writes);
        customers.TrySetIdentity(customers.Current.Scope, new() { UserId = "b", PreferredUsername = "b" });
        await Assert.ThrowsAsync<InvalidOperationException>(() => reader.MarkReadAsync(snapshot, thread, CancellationToken.None));
        Assert.AreEqual(1, backend.Writes);
    }
    [TestMethod]
    public void PagingFiltersAndAdvancesWithoutWrappingOrReplacingTheReadingItem()
    {
        var now = DateTime.UtcNow;
        MessagePreviewRow Row(int minutes, bool unread) => new(new(Guid.NewGuid(), Guid.NewGuid(), null,
            "通知", "摘要", "对方", !unread, true, now.AddMinutes(minutes)), unread, "摘要");
        var newestRead = Row(0, false); var unread1 = Row(-1, true); var read = Row(-2, false); var unread2 = Row(-3, true);
        var cursor = new MessagePreviewCursor(); cursor.Replace([unread2, read, newestRead, unread1]);
        Assert.AreEqual(newestRead, cursor.Current); Assert.IsFalse(cursor.CanPrevious);
        cursor.Move(-1); Assert.AreEqual(0, cursor.Index);
        cursor.Move(3); Assert.AreEqual(unread2, cursor.Current); Assert.IsFalse(cursor.CanNext);
        cursor.Move(1); Assert.AreEqual(unread2, cursor.Current);
        cursor.Filter(true); Assert.HasCount(2, cursor.Visible); Assert.AreEqual(unread1, cursor.Current);
        cursor.MarkRead(unread1.Message.ThreadId); Assert.AreEqual(unread2, cursor.Current);
        cursor.MarkRead(unread2.Message.ThreadId); Assert.IsNull(cursor.Current); Assert.AreEqual(0,cursor.Index);
        cursor.Filter(false); cursor.Move(1);
        var selected = cursor.Current;
        var arrived = Row(1, true);
        Assert.IsTrue(cursor.HasNew([arrived])); Assert.AreEqual(selected,cursor.Current);
        cursor.Replace([arrived,newestRead,unread1,read,unread2]); Assert.AreEqual(selected.Message.ThreadId,cursor.Current.Message.ThreadId);
        Assert.HasCount(5,cursor.Visible); Assert.IsFalse(cursor.HasNew([arrived]));
    }
    public class Backend : DispatchProxy
    {
        public List<PlatformMessage> Rows=[];public int Reads,Writes;public TaskCompletionSource<List<PlatformMessage>>? Delayed;
        protected override object? Invoke(MethodInfo? method,object?[]? args)
        {
            if(method?.Name=="GetMessagesAsync"){Reads++;return Delayed?.Task??Task.FromResult(Rows);}
            if(method?.Name=="GetUnreadMessageCountAsync"){Reads++;return Task.FromResult(new UnreadMessageCount(1));}
            if (method?.Name == "ReadMessageThreadAsync")
            {
                Writes++;
                var thread = (Guid)args![0]!;
                Rows = Rows.Select(row => row.ThreadId == thread ? row with { IsRead = true } : row).ToList();
                return Task.FromResult(new UnreadMessageCount(Rows.Count(row => row.IsIncoming && !row.IsRead)));
            }
            Writes++;throw new InvalidOperationException("预览不得写入或标记已读。");
        }
    }
}
