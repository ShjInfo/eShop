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
        Assert.HasCount(3,snapshot.Rows);Assert.AreEqual(1,snapshot.Unread);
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
    public class Backend : DispatchProxy
    {
        public List<PlatformMessage> Rows=[];public int Reads,Writes;public TaskCompletionSource<List<PlatformMessage>>? Delayed;
        protected override object? Invoke(MethodInfo? method,object?[]? args)
        {
            if(method?.Name=="GetMessagesAsync"){Reads++;return Delayed?.Task??Task.FromResult(Rows);}
            if(method?.Name=="GetUnreadMessageCountAsync"){Reads++;return Task.FromResult(new UnreadMessageCount(1));}
            Writes++;throw new InvalidOperationException("预览不得写入或标记已读。");
        }
    }
}
