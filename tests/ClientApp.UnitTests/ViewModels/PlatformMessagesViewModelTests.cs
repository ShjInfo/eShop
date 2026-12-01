using ClientApp.UnitTests.Mocks;
using eShop.ClientApp.Models.Shops;
using eShop.ClientApp.Models.User;
using eShop.ClientApp.Services.Identity;
using eShop.ClientApp.Services.Shops;

namespace ClientApp.UnitTests.ViewModels;

[TestClass]
public class PlatformMessagesViewModelTests
{
    [TestMethod]
    public async Task PreviewDeepLinkOpensConversationOnlyForExpectedAccountAndOnlyOnce()
    {
        var environment=new EnvironmentStub();var service=new MessageStub();
        var row=(await service.GetMessagesAsync(CancellationToken.None)).Single();
        var vm=new NotificationsViewModel(service,environment,new MockNavigationService());
        vm.ApplyQueryAttributes(new Dictionary<string,object>{{"previewThreadId",row.ThreadId},{"previewSubject",environment.Identity.User.UserId}});
        await vm.InitializeAsync();
        Assert.HasCount(1,vm.Conversation);Assert.AreEqual(1,service.ReadCalls);
        await vm.InitializeAsync();Assert.AreEqual(1,service.ReadCalls);
        var other=new MessageStub();var blocked=new NotificationsViewModel(other,environment,new MockNavigationService());
        blocked.ApplyQueryAttributes(new Dictionary<string,object>{{"previewThreadId",row.ThreadId},{"previewSubject","another-account"}});
        await blocked.InitializeAsync();Assert.IsEmpty(blocked.Conversation);Assert.AreEqual(0,other.ReadCalls);
    }
    [TestMethod]
    public async Task NewlyCollectedIssuesMergeIntoEditedDraftAndOnlyOneSummaryCanBeSent()
    {
        var store=new MemoryLocalMessageStore();var app=new EnvironmentStub();var service=new MessageStub();var id=Guid.NewGuid();
        var first=new NotificationsViewModel(service,app,new MockNavigationService(),store);first.ApplyQueryAttributes(new Dictionary<string,object>{{"reviewMessageContext",new ReviewMessageContext(id,"店铺","owner","问题一",IssueBlocks:["问题一"])}});await first.InitializeAsync();
        first.LetterText="管理员手工整理后的问题一";await first.SaveDraftCommand.ExecuteAsync(null);
        var second=new NotificationsViewModel(service,app,new MockNavigationService(),store);second.ApplyQueryAttributes(new Dictionary<string,object>{{"reviewMessageContext",new ReviewMessageContext(id,"店铺","owner","问题一\n问题二",IssueBlocks:["问题一","问题二"])}});await second.InitializeAsync();
        Assert.Contains("管理员手工整理后的问题一",second.LetterText);Assert.Contains("问题二",second.LetterText);
        await second.SendCommand.ExecuteAsync(null);Assert.HasCount(1,service.Sent);Assert.IsTrue(second.HasSentReviewSummary);Assert.IsFalse(second.CanSendLetter);
        second.LetterSubject="另一个问题";second.LetterText="不要拆分再发";await second.SendCommand.ExecuteAsync(null);Assert.HasCount(1,service.Sent);
    }
    [TestMethod]
    public async Task AlreadySentReviewContextOpensHistoryWithoutCreatingAnotherSummaryDraft()
    {
        var vm=new NotificationsViewModel(new MessageStub(),new EnvironmentStub(),new MockNavigationService());
        vm.ApplyQueryAttributes(new Dictionary<string,object>{{"reviewMessageContext",new ReviewMessageContext(Guid.NewGuid(),"店铺","owner","问题",Guid.NewGuid())}});await vm.InitializeAsync();
        Assert.IsTrue(vm.HasSentReviewSummary);Assert.IsFalse(vm.IsComposing);Assert.IsFalse(vm.CanSendLetter);vm.ComposeCommand.Execute(null);Assert.IsFalse(vm.IsComposing);
    }
    private sealed class ReturnNavigation:INavigationService
    {
        public int Returns {get;private set;}
        public Task InitializeAsync()=>Task.CompletedTask;
        public void SetAuthenticationState(bool value){}
        public Task NavigateToAsync(string route,IDictionary<string,object>? parameters=null)=>Task.CompletedTask;
        public Task PopAsync(){Returns++;return Task.CompletedTask;}
    }
    [TestMethod]
    public async Task ReviewComposeUsesSeparateDraftAndReturnsWithoutOverwritingOrdinaryLetter()
    {
        var store=new MemoryLocalMessageStore();var app=new EnvironmentStub();var service=new MessageStub();var navigation=new ReturnNavigation();
        var ordinary=new NotificationsViewModel(service,app,navigation,store);await ordinary.InitializeAsync();ordinary.RecipientUserName="friend";ordinary.LetterSubject="普通草稿";ordinary.LetterText="普通正文";await ordinary.SaveDraftCommand.ExecuteAsync(null);
        var context=new ReviewMessageContext(Guid.NewGuid(),"审核店铺","test-a","请补齐资料");
        var review=new NotificationsViewModel(service,app,navigation,store);review.ApplyQueryAttributes(new Dictionary<string,object>{{"reviewMessageContext",context}});await review.InitializeAsync();
        Assert.IsTrue(review.HasReviewContext);Assert.IsFalse(review.CanChangeRecipients);Assert.AreEqual("test-a",review.RecipientUserName);Assert.Contains("审核店铺",review.LetterSubject);Assert.AreEqual("请补齐资料",review.LetterText);
        review.LetterText="补充后的审核问题";await review.ReturnToReviewCommand.ExecuteAsync(null);Assert.AreEqual(1,navigation.Returns);
        var reopened=new NotificationsViewModel(service,app,navigation,store);reopened.ApplyQueryAttributes(new Dictionary<string,object>{{"reviewMessageContext",context}});await reopened.InitializeAsync();
        Assert.AreEqual("补充后的审核问题",reopened.LetterText);await reopened.SendCommand.ExecuteAsync(null);Assert.AreEqual(context.ApplicationId,service.Sent.Single().ApplicationId);
        var backToOrdinary=new NotificationsViewModel(service,app,navigation,store);await backToOrdinary.InitializeAsync();Assert.AreEqual("普通草稿",backToOrdinary.LetterSubject);Assert.AreEqual("普通正文",backToOrdinary.LetterText);
    }
    [TestMethod]
    public async Task OutgoingReviewQuestionCanBeViewedBeforeApplicantReplies()
    {
        var applicationId=Guid.NewGuid();var threadId=Guid.NewGuid();
        var outgoing=new PlatformMessage(Guid.NewGuid(),threadId,null,"审核问题","请补齐资料","管理员",false,false,DateTime.UtcNow){ApplicationId=applicationId};
        var service=new MessageStub();service.Related.Add(outgoing);service.Threads[threadId]=[outgoing];
        var vm=new NotificationsViewModel(service,new EnvironmentStub(),new MockNavigationService());vm.ApplyQueryAttributes(new Dictionary<string,object>{{"reviewMessageContext",new ReviewMessageContext(applicationId,"店铺","test-a","问题")}});
        await vm.InitializeAsync();Assert.HasCount(1,vm.ReviewMessages);await vm.OpenCommand.ExecuteAsync(vm.ReviewMessages[0]);Assert.IsTrue(vm.HasConversation);Assert.IsFalse(vm.CanReply);Assert.AreEqual("请补齐资料",vm.Conversation[0].Text);
    }
    [TestMethod]
    public async Task ContactClickPreservesManualRecipientsAndEmojiInsertPreservesWholeSequences()
    {
        var vm=new NotificationsViewModel(new MessageStub(),new EnvironmentStub(),new MockNavigationService());await vm.InitializeAsync();
        Assert.IsFalse(vm.CanSeePlatformContacts);Assert.HasCount(0,vm.PlatformContacts);Assert.HasCount(1,vm.SupportContacts);
        vm.RecipientUserName="manual / other";
        vm.AddRecipientCommand.Execute("support-user");vm.AddRecipientCommand.Execute("SUPPORT-USER");
        Assert.AreEqual("manual，other，support-user",vm.RecipientUserName);
        vm.AddRecipientCommand.Execute("hidden-admin");Assert.AreEqual("manual，other，support-user",vm.RecipientUserName);
        vm.LetterText="前👨‍👩‍👧‍👦后";
        var cursor=vm.InsertEmoji("👍🏽",false,2,0);Assert.AreEqual("前👍🏽👨‍👩‍👧‍👦后",vm.LetterText);Assert.AreEqual(5,cursor);
        await vm.OpenCommand.ExecuteAsync(vm.Items[0]);vm.ReplyText="你好";vm.InsertEmoji("❤️",true,1,0);Assert.AreEqual("你❤️好",vm.ReplyText);
    }
    [TestMethod]
    public void EmojiSelectionNeverSplitsSurrogatesOrCompoundGraphemesOrExceedsLimit()
    {
        var result=MessageTextEditing.Insert("a👍🏽b","😊",2,1);Assert.AreEqual("a😊b",result.Text);
        Assert.ThrowsExactly<InvalidOperationException>(()=>MessageTextEditing.Insert(new string('a',3999),"😀",3999,0));
    }
    [TestMethod]
    public async Task LocalDraftSentAndInboxRestoreOfflineWithoutLeakingToAnotherAccount()
    {
        var store=new MemoryLocalMessageStore();var app=new EnvironmentStub();var service=new MessageStub();
        var vm=new NotificationsViewModel(service,app,new MockNavigationService(),store);await vm.InitializeAsync();
        vm.RecipientUserName="alice|bob";vm.LetterSubject="离线草稿";vm.LetterText="本地正文";await vm.SaveDraftCommand.ExecuteAsync(null);
        service.Offline=true;
        var reopened=new NotificationsViewModel(service,app,new MockNavigationService(),store);await reopened.InitializeAsync();
        Assert.AreEqual("离线草稿",reopened.LetterSubject);Assert.HasCount(1,reopened.Items);Assert.IsTrue(reopened.IsComposing);
        service.Offline=false;await reopened.SendCommand.ExecuteAsync(null);Assert.HasCount(1,reopened.SentItems);
        service.Offline=true;
        var third=new NotificationsViewModel(service,app,new MockNavigationService(),store);await third.InitializeAsync();Assert.HasCount(1,third.SentItems);Assert.AreEqual("",third.LetterText);
        app.Identity.User=new(){UserId="another-account",PreferredUsername="another-user"};
        var other=new NotificationsViewModel(service,app,new MockNavigationService(),store);await other.InitializeAsync();Assert.HasCount(0,other.SentItems);Assert.HasCount(0,other.Items);
    }
    [TestMethod]
    public async Task InboxCleanupPublishesUnreadCountAndRecordingBlocksSending()
    {
        var app=new EnvironmentStub();var service=new MessageStub();
        var catalog=new CatalogViewModel(app,new MockSettingsService(),new MockNavigationService(),messages:service);
        await catalog.RefreshNotificationCountAsync();
        var vm=new NotificationsViewModel(service,app,new MockNavigationService());await vm.InitializeAsync();
        vm.SelectInbox(vm.Items[0].Id,true);Assert.AreEqual(1,vm.SelectedInboxCount);
        await vm.ClearInboxAsync(false);Assert.AreEqual(0,catalog.NotificationCount);Assert.AreEqual(0,vm.SelectedInboxCount);
        vm.RecipientUserName="recipient";vm.LetterSubject="标题";vm.LetterText="正文";vm.IsRecording=true;
        Assert.IsFalse(vm.CanInteract);await vm.SendCommand.ExecuteAsync(null);Assert.HasCount(0,service.Sent);
    }
    [TestMethod]
    public async Task AttachmentsUseCombinedLimitAndAreIncludedForMultipleRecipients()
    {
        var service=new MessageStub();var vm=new NotificationsViewModel(service,new EnvironmentStub(),new MockNavigationService());
        await vm.InitializeAsync();vm.ComposeCommand.Execute(null);
        await vm.AddAttachmentAsync("a.txt",new MemoryStream(new byte[3000000]));
        await vm.AddAttachmentAsync("b.txt",new MemoryStream(new byte[3000000]));
        Assert.HasCount(1,vm.PendingAttachments);Assert.IsFalse(string.IsNullOrEmpty(vm.ErrorMessage));
        vm.RemoveAttachmentCommand.Execute(vm.PendingAttachments[0]);Assert.HasCount(0,vm.PendingAttachments);
        await vm.AddAttachmentAsync("photo.png",new MemoryStream([1,2,3]));
        vm.RecipientUserName="a，b/c|d";vm.LetterSubject="标题";vm.LetterText="正文";
        await vm.SendCommand.ExecuteAsync(null);
        Assert.HasCount(1,service.Sent.Single().Attachments!);Assert.HasCount(0,vm.PendingAttachments);Assert.AreEqual("正式信件已发送，并保存到本地发件箱。",vm.Message);
    }
    [TestMethod]
    public async Task ComposeValidatesAndRetainsRequestOnUncertainSend()
    {
        var service=new MessageStub();var vm=new NotificationsViewModel(service,new EnvironmentStub(),new MockNavigationService());
        await vm.InitializeAsync();vm.ComposeCommand.Execute(null);
        Assert.IsTrue(vm.IsComposing);
        await vm.SendCommand.ExecuteAsync(null);Assert.HasCount(0,service.Sent);
        vm.RecipientUserName=" recipient ";vm.LetterSubject=" 标题 ";vm.LetterText=" 内容 ";service.FailReply=true;
        await vm.SendCommand.ExecuteAsync(null);
        Assert.IsTrue(vm.IsComposing);Assert.AreEqual(" 内容 ",vm.LetterText);
        service.FailReply=false;await vm.SendCommand.ExecuteAsync(null);
        Assert.AreEqual(service.Sent[0].Id,service.Sent[1].Id);
        Assert.AreEqual("recipient",service.Sent[1].RecipientUserName);
        Assert.IsFalse(vm.IsComposing);Assert.AreEqual("",vm.LetterText);Assert.AreEqual("正式信件已发送，并保存到本地发件箱。",vm.Message);
    }
    [TestMethod]
    public async Task InboxReadUpdatesHomepageBadgeAndReplyRetryKeepsSameMessageId()
    {
        var app=new EnvironmentStub();var service=new MessageStub();
        var catalog=new CatalogViewModel(app,new MockSettingsService(),new MockNavigationService(),messages:service);
        await catalog.RefreshNotificationCountAsync();Assert.AreEqual(1,catalog.NotificationCount);
        var vm=new NotificationsViewModel(service,app,new MockNavigationService());
        await vm.InitializeAsync();Assert.HasCount(1,vm.Items);
        await vm.OpenCommand.ExecuteAsync(vm.Items[0]);
        Assert.IsTrue(vm.HasConversation);Assert.AreEqual(0,catalog.NotificationCount);Assert.IsTrue(vm.Items[0].IsRead);
        vm.ReplyText="整改资料已补充";service.FailReply=true;
        await vm.ReplyCommand.ExecuteAsync(null);Assert.IsFalse(string.IsNullOrWhiteSpace(vm.ErrorMessage));
        var first=service.Replies.Single().Id;
        service.FailReply=false;await vm.ReplyCommand.ExecuteAsync(null);
        Assert.AreEqual(first,service.Replies.Last().Id);Assert.AreEqual("",vm.ReplyText);
        Assert.AreEqual("回复已发送。",vm.Message);
    }
    [TestMethod]
    public async Task ProcurementInboxCanOpenAndMarkReadWhenLocalCacheCannotBeWritten()
    {
        var blockedPath = Path.GetTempFileName();
        try
        {
            var app = new EnvironmentStub();
            var service = new MessageStub(procurement: true);
            var navigation = new MockNavigationService();
            var catalog = new CatalogViewModel(app, new MockSettingsService(), navigation, messages: service);
            var store = new LocalMessageStore(Path.Combine(blockedPath, "mail"));
            var viewModel = new NotificationsViewModel(service, app, navigation, store);

            await catalog.RefreshNotificationCountAsync();
            await viewModel.InitializeAsync();
            Assert.AreEqual(1, catalog.NotificationCount);
            var notice = viewModel.Items.Single();
            Assert.IsTrue(notice.IsGroupBuying);
            Assert.AreEqual("查看集采通知", notice.ThreadActionText);
            await viewModel.OpenCommand.ExecuteAsync(notice);

            Assert.AreEqual("距离截单还剩 24 小时。", viewModel.Conversation.Single().Text);
            Assert.IsTrue(viewModel.Items.Single().IsRead);
            Assert.AreEqual(0, catalog.NotificationCount);
            Assert.IsFalse(viewModel.CanReply);
        }
        finally { File.Delete(blockedPath); }
    }

    [TestMethod]
    public async Task LateUnreadCountFromPreviousAccountCannotAppearOnNewAccount()
    {
        var app=new EnvironmentStub();var service=new MessageStub { Pending=new(TaskCreationOptions.RunContinuationsAsynchronously) };
        var catalog=new CatalogViewModel(app,new MockSettingsService(),new MockNavigationService(),messages:service);
        var refresh=catalog.RefreshNotificationCountAsync();
        app.Identity.User=new(){UserId="another-account"};service.Pending.SetResult(new(7));
        await refresh;Assert.AreEqual(0,catalog.NotificationCount);
    }
    [TestMethod]
    public async Task FormalContactDraftHasStableIdentityAndDoesNotOverwriteGenericDraft()
    {
        var store=new MemoryLocalMessageStore();var app=new EnvironmentStub();var service=new MessageStub();var id=Guid.NewGuid();
        var generic=new NotificationsViewModel(service,app,new MockNavigationService(),store);await generic.InitializeAsync();
        generic.RecipientUserName="other";generic.LetterSubject="原草稿";generic.LetterText="保留";await generic.SaveDraftLocallyAsync();generic.Stop();
        var vm=new NotificationsViewModel(service,app,new MockNavigationService(),store);
        vm.ApplyQueryAttributes(new Dictionary<string,object>{{"previewSubject",app.Identity.User.UserId},{"composeFromDirectory",true},{"directoryRecipient","相同昵称"},{"directoryContactId",id}});
        await vm.InitializeAsync();Assert.IsFalse(vm.CanChangeRecipients);Assert.AreEqual("相同昵称",vm.RecipientUserName);
        vm.LetterSubject="正式通知";vm.LetterText="准确投递";await vm.SendCommand.ExecuteAsync(null);
        Assert.AreEqual(id,service.Sent.Single().ContactId);Assert.AreEqual(app.Identity.User.UserId,service.Sent.Single().ExpectedSenderSubject);
        var restored=new NotificationsViewModel(service,app,new MockNavigationService(),store);await restored.InitializeAsync();Assert.AreEqual("原草稿",restored.LetterSubject);vm.Stop();restored.Stop();
    }

    [TestMethod]
    public async Task FormalLetterUncertainRequestSurvivesRestartAndRetriesOriginalPayload()
    {
        var store=new MemoryLocalMessageStore();var app=new EnvironmentStub();var service=new MessageStub{FailReply=true};
        var first=new NotificationsViewModel(service,app,new MockNavigationService(),store);await first.InitializeAsync();
        first.RecipientUserName="recipient";first.LetterSubject="标题";first.LetterText="原文";await first.SendCommand.ExecuteAsync(null);
        var original=service.Sent.Single();Assert.IsTrue(first.IsLetterUncertain);Assert.IsFalse(first.CanEditLetter);first.Stop();
        var next=new NotificationsViewModel(service,app,new MockNavigationService(),store);await next.InitializeAsync();Assert.IsTrue(next.IsLetterUncertain);
        next.LetterText="不能代替原请求";await next.SaveDraftLocallyAsync();service.FailReply=false;await next.SendCommand.ExecuteAsync(null);
        Assert.AreEqual(original,service.Sent.Last());Assert.IsFalse(next.IsLetterUncertain);Assert.IsFalse(next.IsComposing);next.Stop();
    }

    [TestMethod]
    public async Task DefinitiveInitialRejectionAllowsCorrectionButNeverUnlocksAnAlreadyUncertainRequest()
    {
        var app=new EnvironmentStub();var service=new MessageStub{DeliveryError=new MessageDeliveryException(System.Net.HttpStatusCode.BadRequest,"收件人不存在")};
        var vm=new NotificationsViewModel(service,app,new MockNavigationService());await vm.InitializeAsync();vm.RecipientUserName="missing";vm.LetterSubject="标题";vm.LetterText="内容";
        await vm.SendCommand.ExecuteAsync(null);Assert.IsFalse(vm.IsLetterUncertain);Assert.IsTrue(vm.CanEditLetter);
        service.DeliveryError=null;service.FailReply=true;vm.RecipientUserName="recipient";await vm.SendCommand.ExecuteAsync(null);Assert.IsTrue(vm.IsLetterUncertain);
        service.FailReply=false;service.DeliveryError=new MessageDeliveryException(System.Net.HttpStatusCode.BadRequest,"目前无法接收");await vm.SendCommand.ExecuteAsync(null);
        Assert.IsTrue(vm.IsLetterUncertain);Assert.IsFalse(vm.CanEditLetter);Assert.AreEqual(service.Sent[1].Id,service.Sent[2].Id);vm.Stop();
    }

    private sealed class MessageStub(bool procurement = false):IPlatformMessageService
    {
        public List<PlatformMessage> Related {get;}=[];
        public Dictionary<Guid,List<PlatformMessage>> Threads {get;}=[];
        public Task<List<PlatformMessage>> GetApplicationMessagesAsync(Guid applicationId,CancellationToken ct)=>Task.FromResult(Related.Where(x=>x.ApplicationId==applicationId).ToList());
        public Task<MessageContacts> GetContactsAsync(CancellationToken ct)=>Task.FromResult(new MessageContacts(false,[],["support-user"]));
        public bool Offline {get;set;}
        public Task<UnreadMessageCount> ClearInboxAsync(ClearMessageInbox request,CancellationToken ct){_count=0;return Task.FromResult(new UnreadMessageCount(0));}
        public Task<MessageSettings> GetMessageSettingsAsync(CancellationToken ct)=>Task.FromResult(new MessageSettings(5242880));
        public Task<MessageSettings> SetMessageSettingsAsync(MessageSettings request,CancellationToken ct)=>Task.FromResult(request);
        public Task<MessageAttachmentFile> GetAttachmentAsync(Guid id,CancellationToken ct)=>Task.FromResult(new MessageAttachmentFile("test.txt",[1]));
        private readonly PlatformMessage _notice = new(Guid.NewGuid(), Guid.NewGuid(), null,
            procurement ? "截单提醒" : "店铺状态变更通知",
            procurement ? "距离截单还剩 24 小时。" : "停用原因：资料整改",
            "平台", false, true, DateTime.UtcNow) { IsGroupBuying = procurement };
        private int _count=1;
        public bool FailReply {get;set;}
        public Exception? DeliveryError{get;set;}
        public TaskCompletionSource<UnreadMessageCount>? Pending {get;set;}
        public List<ReplyPlatformMessage> Replies {get;}=[];
        public List<SendPlatformMessage> Sent {get;}=[];
        public Task<bool> SendMessageAsync(SendPlatformMessage request,CancellationToken ct)
        {Sent.Add(request);if(DeliveryError is not null)throw DeliveryError;if(FailReply)throw new HttpRequestException();return Task.FromResult(true);}
        public Task<UnreadMessageCount> GetUnreadMessageCountAsync(CancellationToken ct)=>Pending?.Task??Task.FromResult(new UnreadMessageCount(_count));
        public Task<List<PlatformMessage>> GetMessagesAsync(CancellationToken ct)=>Offline?throw new HttpRequestException():Task.FromResult(new List<PlatformMessage>{_notice});
        public Task<List<PlatformMessage>> GetMessageThreadAsync(Guid id,CancellationToken ct)=>Threads.TryGetValue(id,out var rows)?Task.FromResult(rows):GetMessagesAsync(ct);
        public int ReadCalls;
        public Task<UnreadMessageCount> ReadMessageThreadAsync(Guid id,CancellationToken ct){ReadCalls++;_count=0;return Task.FromResult(new UnreadMessageCount(0));}
        public Task<bool> ReplyMessageAsync(Guid id,ReplyPlatformMessage request,CancellationToken ct)
        {Replies.Add(request);if(FailReply)throw new HttpRequestException();return Task.FromResult(true);}
    }
    private sealed class EnvironmentStub:IAppEnvironmentService
    {
        public IdentityStub Identity {get;}=new();
        public IBasketService BasketService=>null!;
        public ICatalogService CatalogService=>null!;
        public IOrderService OrderService=>null!;
        public IIdentityService IdentityService=>Identity;
        public void UpdateDependencies(bool mocks){}
    }
    private sealed class IdentityStub:IIdentityService
    {
        public UserInfo User {get;set;}=new(){UserId="message-owner-"+Guid.NewGuid(),PreferredUsername="message-owner"};
        public bool HasRegisteredAccountForMachine=>true;
        public void MarkRegisteredAccountForMachine(){}
        public Task<UserInfo> GetUserInfoAsync()=>Task.FromResult(User);
        public Task RefreshSessionAsync()=>Task.CompletedTask;
        public Task<string> GetAuthTokenAsync()=>Task.FromResult("token");
        public Task<bool> SignInAsync()=>Task.FromResult(true);
        public Task<bool> SignInAsync(string name,string password)=>SignInAsync();
        public Task<bool> SignOutAsync()=>Task.FromResult(true);
        public Task<bool> SendHeartbeatAsync(string? errorReport=null,CancellationToken ct=default)=>Task.FromResult(true);
    }
}
