using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.Messaging;
using eShop.ClientApp.Messages;
using eShop.ClientApp.Models.Shops;
using eShop.ClientApp.Services;
using eShop.ClientApp.Services.AppEnvironment;
using eShop.ClientApp.Services.Shops;
using eShop.ClientApp.ViewModels.Base;

namespace eShop.ClientApp.ViewModels;

public partial class NotificationsViewModel : ViewModelBase
{
    private readonly IPlatformMessageService service;
    private readonly IAppEnvironmentService environment;
    private readonly ILocalMessageStore _local;
    private readonly IShopApplicationLocationService _reviewIssues;
    private string[] _reviewSourceBlocks=[];
    [ObservableProperty] private bool _hasSentReviewSummary;
    partial void OnHasSentReviewSummaryChanged(bool value)=>OnPropertyChanged(nameof(CanSendLetter));
    public bool CanSendLetter=>CanInteract&&(!HasReviewContext||!HasSentReviewSummary);
    public int MessageBodyMaxLength=>HasReviewContext?int.MaxValue:4000;
    private ReviewMessageContext _reviewContext;
    private string _reviewOwnerSubject;
    private Guid? _previewThreadId;
    private string _previewSubject;
    public NotificationsViewModel(IPlatformMessageService service,IAppEnvironmentService environment,INavigationService navigation,ILocalMessageStore local=null,IShopApplicationLocationService reviewIssues=null):base(navigation)
    {
        this.service=service;this.environment=environment;_local=local??new MemoryLocalMessageStore();_reviewIssues=reviewIssues;
        Conversation.CollectionChanged+=(_,_)=>OnPropertyChanged(nameof(HasConversation));
    }
    public bool HasReviewContext=>_reviewContext is not null;
    public bool CanChangeRecipients=>CanInteract&&!HasReviewContext;
    public string ReviewContextTitle=>_reviewContext is {} context?$"当前审核：{context.ShopName}":"";
    public ObservableCollection<PlatformMessage> ReviewMessages {get;}=new();
    [ObservableProperty] private string _reviewMessagesMessage="";
    public override void ApplyQueryAttributes(IDictionary<string,object> query)
    {
        base.ApplyQueryAttributes(query);
        _previewThreadId=query.TryGetValue("previewThreadId",out var thread)&&Guid.TryParse(thread?.ToString(),out var id)?id:null;
        _previewSubject=query.TryGetValue("previewSubject",out var subject)?subject?.ToString():null;
        if(query.TryGetValue("reviewMessageContext",out var value)&&value is ReviewMessageContext context&&context.ApplicationId!=Guid.Empty){_reviewContext=context;HasSentReviewSummary=context.SentMessageId.HasValue;}
        NotifyReviewContext();
    }
    private void NotifyReviewContext()
    {OnPropertyChanged(nameof(HasReviewContext));OnPropertyChanged(nameof(CanChangeRecipients));OnPropertyChanged(nameof(ReviewContextTitle));OnPropertyChanged(nameof(CanSendLetter));OnPropertyChanged(nameof(MessageBodyMaxLength));}
    private SendPlatformMessage CreateReviewDraft()=>new(Guid.NewGuid(),string.IsNullOrWhiteSpace(_reviewContext.ApplicantName)?"当前店铺申请人":_reviewContext.ApplicantName,
        "店铺申请审核问题汇总："+_reviewContext.ShopName,_reviewContext.ReviewText,[],_reviewContext.ApplicationId);
    [RelayCommand]
    private async Task ReturnToReviewAsync()
    {
        if(!HasReviewContext||!CanInteract)return;
        try{await SaveDraftLocallyAsync();await NavigationService.PopAsync();}
        catch(Exception ex){ErrorMessage="返回审核页失败："+ex.Message;}
    }
    private async Task RefreshReviewMessagesAsync()
    {
        if(_reviewContext is not {} context||_mailbox is null)return;
        try
        {
            var rows=await service.GetApplicationMessagesAsync(context.ApplicationId,_lifetime.Token);
            if(_reviewIssues is not null)HasSentReviewSummary=(await _reviewIssues.GetApplicationReviewIssuesAsync(context.ApplicationId,_lifetime.Token)).SentMessageId.HasValue;
            if(!await IsSameAccountAsync())return;
            ReviewMessages.Clear();foreach(var row in rows.GroupBy(x=>x.ThreadId).Select(g=>g.OrderByDescending(x=>x.CreatedOnUtc).First()).OrderByDescending(x=>x.CreatedOnUtc))ReviewMessages.Add(row);
            foreach(var row in rows.GroupBy(x=>x.ThreadId))
            {
                _mailbox.Threads[row.Key]=await service.GetMessageThreadAsync(row.Key,_lifetime.Token);
                if(!await IsSameAccountAsync())return;
                foreach(var file in _mailbox.Threads[row.Key].SelectMany(x=>x.Attachments))await DownloadAttachmentAsync(file);
            }
            await _local.SaveAsync(_subject,_userName,_mailbox);ReviewMessagesMessage="发送前可编辑正文；已发送的消息可查看与回复。";
        }
        catch(OperationCanceledException)when(_lifetime.IsCancellationRequested){}
        catch(Exception ex){ReviewMessagesMessage=ex is HttpRequestException?"暂时无法同步审核私信，当前显示本地记录。":ex.Message;}
    }
    public IReadOnlyList<string> CommonEmojis {get;}=["😀","😊","😂","🥰","😎","🤔","😢","🙏","👍","👏","🎉","❤️","🌹","☀️","✅","🤝","👍🏽","👨‍👩‍👧‍👦"];
    public ObservableCollection<string> PlatformContacts {get;}=new();
    public ObservableCollection<string> SupportContacts {get;}=new();
    [ObservableProperty] private bool _canSeePlatformContacts;
    [ObservableProperty] private string _contactsMessage="";
    [ObservableProperty] private bool _showEmojiPicker;
    [ObservableProperty] private bool _showReplyEmojiPicker;
    [RelayCommand] private void ToggleEmojis(){if(CanInteract)ShowEmojiPicker=!ShowEmojiPicker;}
    [RelayCommand] private void ToggleReplyEmojis(){if(CanInteract)ShowReplyEmojiPicker=!ShowReplyEmojiPicker;}
    public int InsertEmoji(string emoji,bool reply,int cursor,int selectionLength)
    {
        if(!CanInteract||reply&&!CanReply||!CommonEmojis.Contains(emoji))return cursor;
        try
        {
            var result=MessageTextEditing.Insert(reply?ReplyText:LetterText,emoji,cursor,selectionLength);
            if(reply)ReplyText=result.Text;else LetterText=result.Text;
            ErrorMessage="";return result.Cursor;
        }
        catch(InvalidOperationException ex){ErrorMessage=ex.Message;return cursor;}
    }
    [RelayCommand]
    private void AddRecipient(string userName)
    {
        if(!CanChangeRecipients||!PlatformContacts.Concat(SupportContacts).Contains(userName,StringComparer.OrdinalIgnoreCase))return;
        var names=(RecipientUserName??"").Split(['，',',','/','|'],StringSplitOptions.TrimEntries|StringSplitOptions.RemoveEmptyEntries);
        RecipientUserName=string.Join("，",names.Append(userName).Distinct(StringComparer.OrdinalIgnoreCase));
    }
    private async Task LoadContactsAsync()
    {
        PlatformContacts.Clear();SupportContacts.Clear();CanSeePlatformContacts=false;ContactsMessage="";
        try
        {
            var contacts=await service.GetContactsAsync(_lifetime.Token);
            if(!await IsSameAccountAsync())return;
            CanSeePlatformContacts=contacts.CanSeePlatformUsers;
            if(CanSeePlatformContacts)foreach(var name in contacts.PlatformUsers??[])PlatformContacts.Add(name);
            foreach(var name in contacts.SupportUsers??[])SupportContacts.Add(name);
            ContactsMessage=SupportContacts.Count==0?"暂无可接收私信的平台客服（售后）；仍可手动填写收件人用户名。":"点击用户名可加入收件人；再次点击不会重复添加。";
        }
        catch(OperationCanceledException)when(_lifetime.IsCancellationRequested){}
        catch(Exception){ContactsMessage="联系人暂时无法加载，可刷新消息重试或手动填写用户名。";}
    }
    private LocalMailbox _mailbox;
    private string _userName;
    private bool _restoringDraft;
    private CancellationTokenSource _draftSave;
    public ObservableCollection<LocalSentLetter> SentItems {get;}=new();
    private void QueueDraftSave()
    {
        if(_restoringDraft||IsWorking||_mailbox is null)return;
        _draftSave?.Cancel();_draftSave=new();
        _=SaveDraftAfterDelayAsync(_draftSave.Token);
    }
    private async Task SaveDraftAfterDelayAsync(CancellationToken ct)
    {
        try{await Task.Delay(500,ct);await SaveDraftLocallyAsync();}
        catch(OperationCanceledException){}
        catch(Exception ex){ErrorMessage="草稿本地保存失败："+ex.Message;}
    }
    public async Task SaveDraftLocallyAsync()
    {
        if(_mailbox is null||_restoringDraft||!await IsSameAccountAsync())return;
        var draft=string.IsNullOrEmpty(RecipientUserName)&&string.IsNullOrEmpty(LetterSubject)&&string.IsNullOrEmpty(LetterText)&&PendingAttachments.Count==0
            ?null:new SendPlatformMessage(_sendId,RecipientUserName,LetterSubject,LetterText,PendingAttachments.ToArray(),_reviewContext?.ApplicationId);
        if(_reviewContext is {} context)
        {
            if(draft is null){_mailbox.ReviewDrafts.Remove(context.ApplicationId);_mailbox.ReviewDraftSources.Remove(context.ApplicationId);}
            else{_mailbox.ReviewDrafts[context.ApplicationId]=draft;_mailbox.ReviewDraftSources[context.ApplicationId]=_reviewSourceBlocks;}
        }
        else _mailbox.Draft=draft;
        await _local.SaveAsync(_subject,_userName,_mailbox);
    }
    [RelayCommand]
    private async Task SaveDraftAsync()
    {
        try
        {
            if(_mailbox is null||!await IsSameAccountAsync()){ErrorMessage="请正常登录后保存草稿。";return;}
            await SaveDraftLocallyAsync();
            Message = _local switch
            {
                MemoryLocalMessageStore => "草稿仅保留在本次运行中，关闭应用后会丢失。",
                LocalMessageStore { IsTemporary: true } => "草稿已保存到临时目录，系统清理缓存后可能丢失。",
                _ => "草稿已保存到当前账号的本地信箱。"
            };
        }
        catch(Exception ex){ErrorMessage="草稿本地保存失败："+ex.Message;}
    }
    private async Task LoadLocalMailboxAsync()
    {
        try { _mailbox=await _local.LoadAsync(_subject,_userName); }
        catch(Exception ex) when(ex is UnauthorizedAccessException or IOException or System.Text.Json.JsonException)
        {
            _mailbox=new LocalMailbox { Subject=_subject };
            Message="本地私信缓存不可用，仍可在线查看和标记已读。";
        }
        if(!await IsSameAccountAsync())return;
        Items.Clear();foreach(var row in _mailbox.Inbox)Items.Add(row);
        SentItems.Clear();foreach(var row in _mailbox.Sent.OrderByDescending(x=>x.SentOnUtc))SentItems.Add(row);
        _restoringDraft=true;
        try
        {
            var draft=_mailbox.Draft;
            if(_reviewContext is {} context)
            {
                var stored=_mailbox.ReviewDrafts.GetValueOrDefault(context.ApplicationId);
                var sources=context.IssueBlocks??[context.ReviewText];
                var previous=_mailbox.ReviewDraftSources.GetValueOrDefault(context.ApplicationId)??[];
                _reviewSourceBlocks=previous.Concat(sources).Distinct().ToArray();
                draft=stored??(HasSentReviewSummary?null:CreateReviewDraft());
                if(stored is not null)
                {
                    var additions=sources.Where(x=>!previous.Contains(x)&&(previous.Length>0||!stored.Text.Contains(x))).ToArray();
                    if(additions.Length>0)draft=stored with{Text=stored.Text+"\n\n新增审核事项：\n"+string.Join("\n\n",additions)};
                }
            }
            if(draft is not null)
            {
                RecipientUserName=draft.RecipientUserName;LetterSubject=draft.Subject;LetterText=draft.Text;
                PendingAttachments.Clear();foreach(var file in draft.Attachments??[])PendingAttachments.Add(file);
                _sendId=draft.Id;IsComposing=true;OnPropertyChanged(nameof(AttachmentSummary));
            }
        }
        finally{_restoringDraft=false;}
        if(_reviewContext is {} review)
        {
            ReviewMessages.Clear();foreach(var row in _mailbox.Threads.Values.SelectMany(x=>x).Where(x=>x.ApplicationId==review.ApplicationId)
                .GroupBy(x=>x.ThreadId).Select(g=>g.OrderByDescending(x=>x.CreatedOnUtc).First()).OrderByDescending(x=>x.CreatedOnUtc))ReviewMessages.Add(row);
        }
    }
    private async Task SaveLocalInboxAsync()
    {
        _mailbox.Inbox=Items.ToList();
        await _local.SaveAsync(_subject,_userName,_mailbox);
    }
    private async Task CacheInboxAsync()
    {
        try { await SaveLocalInboxAsync(); }
        catch(Exception ex) when(ex is UnauthorizedAccessException or IOException)
        {
            Message="本地私信缓存不可用，仍可在线查看和标记已读。";
        }
    }
    private CancellationTokenSource _lifetime=new();
    private string _subject;
    private Guid _replyId=Guid.NewGuid();
    private Guid _sendId=Guid.NewGuid();
    private readonly HashSet<Guid> _selectedInboxIds=[];
    [ObservableProperty] private bool _isRecording;
    partial void OnIsRecordingChanged(bool value){OnPropertyChanged(nameof(CanInteract));OnPropertyChanged(nameof(CanReply));OnPropertyChanged(nameof(CanChangeRecipients));OnPropertyChanged(nameof(CanSendLetter));}
    public int SelectedInboxCount=>_selectedInboxIds.Count;
    public void SelectInbox(Guid id,bool selected)
    {if(selected)_selectedInboxIds.Add(id);else _selectedInboxIds.Remove(id);OnPropertyChanged(nameof(SelectedInboxCount));}
    private void ResetInboxSelection(){_selectedInboxIds.Clear();OnPropertyChanged(nameof(SelectedInboxCount));}
    public async Task<long> GetRemainingAttachmentBytesAsync()
    {MaxAttachmentBytes=(await service.GetMessageSettingsAsync(_lifetime.Token)).MaxAttachmentBytes;return MaxAttachmentBytes-PendingAttachments.Sum(x=>x.Content.LongLength);}
    public async Task ClearInboxAsync(bool readOnly)
    {
        if(IsWorking||IsRecording)return;
        ErrorMessage=Message="";
        if(!readOnly&&_selectedInboxIds.Count==0){ErrorMessage="请先勾选要清理的收件记录。";return;}
        IsWorking=true;
        try
        {
            if(!await IsSameAccountAsync())return;
            var ids=Items.Where(x=>readOnly?x.IsRead:_selectedInboxIds.Contains(x.Id)).Select(x=>x.Id).ToArray();
            foreach(var id in ids){_mailbox.DeletedIds.Add(id);_mailbox.PendingDeletedIds.Add(id);}
            foreach(var row in Items.Where(x=>ids.Contains(x.Id)).ToArray())
            {
                Items.Remove(row);
                if(_mailbox.Threads.TryGetValue(row.ThreadId,out var cached))
                    foreach(var file in cached.SelectMany(x=>x.Attachments))await _local.RemoveFileAsync(_subject,_userName,file.Id);
                _mailbox.Threads.Remove(row.ThreadId);_mailbox.PendingReadThreads.Remove(row.ThreadId);
            }
            Conversation.Clear();SelectedMessage=null;ResetInboxSelection();
            await SaveLocalInboxAsync();PublishCount(Items.Count(x=>!x.IsRead));
            Message="本地收件记录已清理。";
            try{await SynchronizeLocalChangesAsync();}
            catch(HttpRequestException){Message="本地收件记录已清理，联网后同步。";}
        }
        catch(Exception ex){ErrorMessage=ex is HttpRequestException?"清理结果未确认，请刷新收件箱核实。":ex.Message;}
        finally{IsWorking=false;}
    }
    public ObservableCollection<MessageAttachmentFile> PendingAttachments {get;}=new();
    [ObservableProperty] private long _maxAttachmentBytes=5242880;
    public string AttachmentSummary=>$"附件共 {PendingAttachments.Sum(x=>x.Content.LongLength)/1048576d:0.##} MB，上限 {MaxAttachmentBytes/1048576d:0.##} MB";
    partial void OnMaxAttachmentBytesChanged(long value)=>OnPropertyChanged(nameof(AttachmentSummary));
    public async Task AddAttachmentAsync(string name,Stream source)
    {
        if(IsWorking)return;
        IsWorking=true;ErrorMessage=Message="";
        try
        {
            MaxAttachmentBytes=(await service.GetMessageSettingsAsync(_lifetime.Token)).MaxAttachmentBytes;
            using var bytes=new MemoryStream();var buffer=new byte[8192];int count;
            var remaining=MaxAttachmentBytes-PendingAttachments.Sum(x=>x.Content.LongLength);
            while((count=await source.ReadAsync(buffer,_lifetime.Token))>0)
            {if(bytes.Length+count>remaining)throw new InvalidOperationException($"本封私信附件总大小不能超过 {MaxAttachmentBytes/1048576d:0.##} MB。");bytes.Write(buffer,0,count);}
            if(bytes.Length==0)throw new InvalidOperationException("不能添加空文件。");
            if(!await IsSameAccountAsync())return;
            PendingAttachments.Add(new(Path.GetFileName(name),bytes.ToArray()));_sendId=Guid.NewGuid();OnPropertyChanged(nameof(AttachmentSummary));
            await SaveDraftLocallyAsync();
        }
        catch(Exception ex){ErrorMessage=ex.Message;}
        finally{IsWorking=false;}
    }
    [RelayCommand]
    private void RemoveAttachment(MessageAttachmentFile file)
    {if(IsWorking)return;PendingAttachments.Remove(file);_sendId=Guid.NewGuid();OnPropertyChanged(nameof(AttachmentSummary));QueueDraftSave();}
    public async Task<MessageAttachmentFile> DownloadAttachmentAsync(MessageAttachmentInfo info)
    {
        if(!await IsSameAccountAsync())throw new InvalidOperationException("账号已切换，请重新打开私信。");
        var cached=await _local.LoadFileAsync(_subject,_userName,info);
        if(cached is not null)return cached;
        var result=await service.GetAttachmentAsync(info.Id,_lifetime.Token);
        if(!await IsSameAccountAsync())throw new InvalidOperationException("账号已切换，请重新打开私信。");
        await _local.SaveFileAsync(_subject,_userName,info.Id,result);
        return result;
    }
    public async Task<string> PrepareAttachmentForOpeningAsync(MessageAttachmentInfo info)
    {
        var file=await DownloadAttachmentAsync(info);
        return await _local.PrepareOpenFileAsync(_subject,_userName,info,file);
    }
    [ObservableProperty] private bool _isComposing;
    [ObservableProperty] private string _recipientUserName="";
    [ObservableProperty] private string _letterSubject="";
    [ObservableProperty] private string _letterText="";
    partial void OnRecipientUserNameChanged(string value){if(!IsWorking)_sendId=Guid.NewGuid();QueueDraftSave();}
    partial void OnLetterSubjectChanged(string value){if(!IsWorking)_sendId=Guid.NewGuid();QueueDraftSave();}
    partial void OnLetterTextChanged(string value){if(!IsWorking)_sendId=Guid.NewGuid();QueueDraftSave();}
    private void ClearLetter(){IsComposing=false;RecipientUserName=LetterSubject=LetterText="";PendingAttachments.Clear();OnPropertyChanged(nameof(AttachmentSummary));_sendId=Guid.NewGuid();}
    [ObservableProperty] private bool _isWorking;
    [ObservableProperty] private string _errorMessage="";
    [ObservableProperty] private string _message="";
    [ObservableProperty] private string _replyText="";
    [ObservableProperty] private PlatformMessage _selectedMessage;
    public bool HasConversation=>Conversation.Count>0;
    public bool CanReply=>CanInteract&&SelectedMessage is { IsGroupBuying:false };
    public bool CanInteract=>!IsWorking&&!IsRecording;
    partial void OnIsWorkingChanged(bool value){OnPropertyChanged(nameof(CanInteract));OnPropertyChanged(nameof(CanReply));OnPropertyChanged(nameof(CanChangeRecipients));OnPropertyChanged(nameof(CanSendLetter));}
    public ObservableCollection<PlatformMessage> Items {get;}=new();
    public ObservableCollection<PlatformMessage> Conversation {get;}=new();
    partial void OnSelectedMessageChanged(PlatformMessage value)=>OnPropertyChanged(nameof(CanReply));
    partial void OnReplyTextChanged(string value){if(!IsWorking)_replyId=Guid.NewGuid();}
    public override async Task InitializeAsync()
    {
        if(_lifetime.IsCancellationRequested){_lifetime.Dispose();_lifetime=new();}
        await RefreshAsync();
        var requested=_previewThreadId;var expectedSubject=_previewSubject;
        _previewThreadId=null;_previewSubject=null;
        if(requested.HasValue&&expectedSubject==_subject&&await IsSameAccountAsync()&&
            Items.FirstOrDefault(row=>row.ThreadId==requested.Value) is {} message)
            await OpenAsync(message);
    }
    public void Stop(){_draftSave?.Cancel();_lifetime.Cancel();}
    private async Task<bool> IsSameAccountAsync()
    {
        var current=await environment.IdentityService.GetUserInfoAsync();
        if(!current.IsGuest&&current.UserId==_subject)return true;
        _reviewContext=null;_reviewOwnerSubject=null;ReviewMessages.Clear();NotifyReviewContext();_mailbox=null;_draftSave?.Cancel();PlatformContacts.Clear();SupportContacts.Clear();CanSeePlatformContacts=false;SentItems.Clear();Items.Clear();Conversation.Clear();SelectedMessage=null;ReplyText="";ClearLetter();ResetInboxSelection();
        return false;
    }
    private void PublishCount(int count)=>WeakReferenceMessenger.Default.Send(new NotificationCountChangedMessage(count,_subject));

    [RelayCommand]
    private async Task RefreshAsync()
    {
        if(IsWorking||IsRecording)return;
        IsWorking=true;ErrorMessage=Message="";
        try
        {
            var user=await environment.IdentityService.GetUserInfoAsync();
            if(user.IsGuest||string.IsNullOrWhiteSpace(user.UserId)){PlatformContacts.Clear();SupportContacts.Clear();CanSeePlatformContacts=false;Items.Clear();Conversation.Clear();SelectedMessage=null;ClearLetter();ErrorMessage="请登录后查看私信。";return;}
            if(_subject!=user.UserId){_mailbox=null;PlatformContacts.Clear();SupportContacts.Clear();CanSeePlatformContacts=false;ContactsMessage="";Items.Clear();Conversation.Clear();SelectedMessage=null;ReplyText="";ClearLetter();}
            _subject=user.UserId;
            if(_reviewOwnerSubject is not null&&_reviewOwnerSubject!=user.UserId){_reviewContext=null;ReviewMessages.Clear();NotifyReviewContext();}
            if(HasReviewContext)_reviewOwnerSubject=user.UserId;
            _userName=user.PreferredUsername??user.UserId;
            if(_mailbox is null)await LoadLocalMailboxAsync();
            await SynchronizeLocalChangesAsync();
            var rows=await service.GetMessagesAsync(_lifetime.Token);
            MaxAttachmentBytes=(await service.GetMessageSettingsAsync(_lifetime.Token)).MaxAttachmentBytes;
            var count=await service.GetUnreadMessageCountAsync(_lifetime.Token);
            _lifetime.Token.ThrowIfCancellationRequested();
            if(!await IsSameAccountAsync())return;
            var merged=Items.Concat(rows).Where(x=>!_mailbox.DeletedIds.Contains(x.Id)).GroupBy(x=>x.Id).Select(x=>x.Last()).OrderBy(x=>x.IsRead).ThenByDescending(x=>x.CreatedOnUtc).ToArray();
            Items.Clear();ResetInboxSelection();foreach(var row in merged)Items.Add(row);PublishCount(count.Count);await CacheInboxAsync();
            foreach(var group in rows.GroupBy(x=>x.ThreadId))
            {
                var thread=_mailbox.Threads.GetValueOrDefault(group.Key);
                if(thread is null||group.Any(row=>!thread.Any(saved=>saved.Id==row.Id)))thread=await service.GetMessageThreadAsync(group.Key,_lifetime.Token);
                if(!await IsSameAccountAsync())return;
                _mailbox.Threads[group.Key]=thread;
                foreach(var file in thread.SelectMany(x=>x.Attachments))await DownloadAttachmentAsync(file);
            }
            await CacheInboxAsync();
            await LoadContactsAsync();
            await RefreshReviewMessagesAsync();
        }
        catch(OperationCanceledException)when(_lifetime.IsCancellationRequested){}
        catch(Exception ex){ErrorMessage=ex is HttpRequestException or TaskCanceledException?"暂未联网，当前显示本地信件；请联网后发送或刷新同步未读。":ex.Message;}
        finally{IsWorking=false;}
    }
    private async Task LoadConversationAsync(PlatformMessage message)
    {
        List<PlatformMessage> rows;UnreadMessageCount count;
        try
        {
            rows=await service.GetMessageThreadAsync(message.ThreadId,_lifetime.Token);
            count=await service.ReadMessageThreadAsync(message.ThreadId,_lifetime.Token);
        }
        catch(Exception ex)when(ex is HttpRequestException||ex is TaskCanceledException&&!_lifetime.IsCancellationRequested)
        {
            rows=_mailbox.Threads.GetValueOrDefault(message.ThreadId)??[message];
            _mailbox.PendingReadThreads.Add(message.ThreadId);
            count=new(Items.Count(x=>!x.IsRead&&x.ThreadId!=message.ThreadId));
        }
        _lifetime.Token.ThrowIfCancellationRequested();
        if(!await IsSameAccountAsync())return;
        Conversation.Clear();foreach(var row in rows)Conversation.Add(row.IsIncoming?row with{IsRead=true}:row);
        SelectedMessage=Conversation.LastOrDefault(row=>row.IsIncoming);
        for(var i=0;i<Items.Count;i++)if(Items[i].ThreadId==message.ThreadId)Items[i]=Items[i] with{IsRead=true};
        for(var i=0;i<ReviewMessages.Count;i++)if(ReviewMessages[i].ThreadId==message.ThreadId&&ReviewMessages[i].IsIncoming)ReviewMessages[i]=ReviewMessages[i] with{IsRead=true};
        _mailbox.Threads[message.ThreadId]=Conversation.ToList();
        PublishCount(count.Count);
        await CacheInboxAsync();
    }
    private async Task SynchronizeLocalChangesAsync()
    {
        if(_mailbox.PendingDeletedIds.Count==0&&_mailbox.PendingReadThreads.Count==0)return;
        foreach(var batch in _mailbox.PendingDeletedIds.ToArray().Chunk(100))
        {await service.ClearInboxAsync(new(batch),_lifetime.Token);foreach(var id in batch)_mailbox.PendingDeletedIds.Remove(id);}
        foreach(var thread in _mailbox.PendingReadThreads.ToArray())await service.ReadMessageThreadAsync(thread,_lifetime.Token);
        _mailbox.PendingReadThreads.Clear();await CacheInboxAsync();
    }
    [RelayCommand]
    private void Compose()
    {
        if(IsWorking)return;
        if(HasReviewContext&&HasSentReviewSummary){Message="本次申请的审核问题已汇总发送，请查看已有会话和回复。";return;}
        if(HasReviewContext&&string.IsNullOrEmpty(LetterText)&&string.IsNullOrEmpty(LetterSubject))
        {
            var draft=CreateReviewDraft();RecipientUserName=draft.RecipientUserName;LetterSubject=draft.Subject;LetterText=draft.Text;_sendId=draft.Id;
        }
        IsComposing=true;SelectedMessage=null;Conversation.Clear();ErrorMessage=Message="";
    }
    [RelayCommand]
    private void CancelCompose(){if(!IsWorking)IsComposing=false;}
    [RelayCommand]
    private async Task SendAsync()
    {
        if(IsWorking||IsRecording)return;
        if(HasReviewContext&&HasSentReviewSummary){ErrorMessage="本次申请的审核问题已汇总发送，无需逐项重复发信。";return;}
        ErrorMessage=Message="";
        var recipients=(RecipientUserName??"").Split(['，',',','/','|'],StringSplitOptions.TrimEntries|StringSplitOptions.RemoveEmptyEntries);
        if(recipients.Length==0||recipients.Any(x=>x.Length>256)){ErrorMessage="请填写收件人的用户名，每个用户名最多 256 字。";return;}
        if(string.IsNullOrWhiteSpace(LetterSubject)||LetterSubject.Trim().Length>500){ErrorMessage="请填写标题（1 至 500 字）。";return;}
        if(string.IsNullOrWhiteSpace(LetterText)||LetterText.Trim().Length>4000){ErrorMessage="请填写内容（1 至 4000 字）。";return;}
        IsWorking=true;
        try
        {
            if(!await IsSameAccountAsync())return;
            await SaveDraftLocallyAsync();
            var request=new SendPlatformMessage(_sendId,RecipientUserName.Trim(),LetterSubject.Trim(),LetterText.Trim(),PendingAttachments.ToArray(),_reviewContext?.ApplicationId);
            await service.SendMessageAsync(request,_lifetime.Token);
            _lifetime.Token.ThrowIfCancellationRequested();
            if(!await IsSameAccountAsync())return;
            var files=new List<MessageAttachmentInfo>();
            foreach(var file in request.Attachments)
            {var id=Guid.NewGuid();await _local.SaveFileAsync(_subject,_userName,id,file);files.Add(new(id,file.FileName,file.Content.LongLength));}
            var sent=new LocalSentLetter(request.Id,request.RecipientUserName,request.Subject,request.Text,DateTime.UtcNow,files,request.ApplicationId);
            _mailbox.Sent.RemoveAll(x=>x.Id==request.Id);_mailbox.Sent.Insert(0,sent);
            if(_reviewContext is {} context){_mailbox.ReviewDrafts.Remove(context.ApplicationId);_mailbox.ReviewDraftSources.Remove(context.ApplicationId);HasSentReviewSummary=true;}else _mailbox.Draft=null;
            await _local.SaveAsync(_subject,_userName,_mailbox);
            SentItems.Clear();foreach(var row in _mailbox.Sent)SentItems.Add(row);
            ClearLetter();Message="私信已发送，并保存到本地发件箱。";
            await RefreshReviewMessagesAsync();
        }
        catch(OperationCanceledException)when(_lifetime.IsCancellationRequested){}
        catch(Exception ex){ErrorMessage=ex is HttpRequestException or TaskCanceledException?"发送结果未确认，可保持内容不变后重试，不会重复发送。":ex.Message;}
        finally{IsWorking=false;}
    }
    [RelayCommand]
    private async Task OpenAsync(PlatformMessage message)
    {
        if(IsWorking||message is null)return;
        IsWorking=true;IsComposing=false;ErrorMessage=Message="";ReplyText="";
        try{await LoadConversationAsync(message);}
        catch(OperationCanceledException)when(_lifetime.IsCancellationRequested){}
        catch(Exception ex){ErrorMessage=ex is HttpRequestException or TaskCanceledException?"会话加载失败，请重试。":ex.Message;}
        finally{IsWorking=false;}
    }
    [RelayCommand]
    private async Task ReplyAsync()
    {
        if(!CanReply)return;
        ErrorMessage=Message="";
        if(string.IsNullOrWhiteSpace(ReplyText)||ReplyText.Trim().Length>4000){ErrorMessage="请填写 1 至 4000 字的回复。";return;}
        IsWorking=true;
        try
        {
            if(!await IsSameAccountAsync())return;
            var parent=SelectedMessage;
            await service.ReplyMessageAsync(parent.Id,new(_replyId,ReplyText.Trim()),_lifetime.Token);
            if(!await IsSameAccountAsync())return;
            var sent=new LocalSentLetter(_replyId,parent.FromName,"回复："+parent.Subject,ReplyText.Trim(),DateTime.UtcNow,[],parent.ApplicationId);
            _mailbox.Sent.RemoveAll(x=>x.Id==sent.Id);_mailbox.Sent.Insert(0,sent);
            SentItems.Clear();foreach(var row in _mailbox.Sent)SentItems.Add(row);
            await _local.SaveAsync(_subject,_userName,_mailbox);
            await LoadConversationAsync(parent);
            ReplyText="";_replyId=Guid.NewGuid();Message="回复已发送。";
            await RefreshReviewMessagesAsync();
        }
        catch(OperationCanceledException)when(_lifetime.IsCancellationRequested){}
        catch(Exception ex){ErrorMessage=ex is HttpRequestException or TaskCanceledException?"回复结果未确认，请刷新会话核实后重试。":ex.Message;}
        finally{IsWorking=false;}
    }
}
