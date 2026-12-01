using Plugin.Maui.Audio;

namespace eShop.ClientApp.Views;

public sealed class NotificationsView : ContentPageBase
{
    private readonly NotificationsContentView _mailbox;

    public NotificationsView(NotificationsViewModel viewModel)
    {
        Title = "私信";
        BindingContext = viewModel;
        _mailbox = new NotificationsContentView(viewModel, this);
        Content = _mailbox;
        TaskPageNavigation.Attach(this, mayLeave: async () =>
        {
            if (!viewModel.CanInteract) throw new InvalidOperationException("请先完成当前发送或停止录音，再返回。");
            await viewModel.SaveDraftLocallyAsync();
            return true;
        });
    }

    protected override void OnAppearing()
    {
        _mailbox.Resume();
        base.OnAppearing();
    }

    protected override async void OnDisappearing()
    {
        await _mailbox.StopAsync();
        base.OnDisappearing();
    }
}

public partial class NotificationsContentView : ContentView
{
    internal Func<Guid, Task> OpenUnifiedConversation { get; set; }
    private readonly Page _owner;
    private bool _closing;
    private async void OnSendLetterClicked(object sender,EventArgs e)
    {
        if(BindingContext is not NotificationsViewModel vm||!vm.CanSendLetter)return;
        if(!vm.IsLetterUncertain)
        {
            var body=$"收件人：{vm.RecipientUserName}\n标题：{vm.LetterSubject}\n附件：{vm.PendingAttachments.Count} 个\n\n{vm.LetterText}\n\n正文和附件将由平台保存，不使用私聊端到端加密。";
            if(!await _owner.DisplayAlertAsync("核对正式信件",body,"确认发送","返回修改"))return;
        }
        await vm.SendCommand.ExecuteAsync(null);
    }
    private async void OnRealtimeChatClicked(object sender,EventArgs e)
    {
        var services=Handler.MauiContext.Services;
        await Navigation.PushModalAsync(new ShopChatListPage(Microsoft.Extensions.DependencyInjection.ServiceProviderServiceExtensions.GetRequiredService<Services.Shops.ShopRegistrationService>(services),Microsoft.Extensions.DependencyInjection.ServiceProviderServiceExtensions.GetRequiredService<Services.Identity.CustomerContext>(services)));
    }
    private IAudioRecorder _recorder;
    private string _recordingPath;
    private IDispatcherTimer _recordingTimer;
    private int _recordingSeconds;
    private int _maxRecordingSeconds;
    private bool _recordingTransition;
    private bool _stoppingRecording;
    private void OnInboxSelectionChanged(object sender,CheckedChangedEventArgs e)
    {if(sender is CheckBox{BindingContext:Models.Shops.PlatformMessage message}&&BindingContext is NotificationsViewModel vm)vm.SelectInbox(message.Id,e.Value);}
    private async void OnClearSelectedClicked(object sender,EventArgs e)=>await ClearInboxAsync(false);
    private async void OnClearReadClicked(object sender,EventArgs e)=>await ClearInboxAsync(true);
    private async Task ClearInboxAsync(bool readOnly)
    {
        if(BindingContext is not NotificationsViewModel vm||!vm.CanInteract)return;
        if(!readOnly&&vm.SelectedInboxCount==0){vm.ErrorMessage="请先勾选要清理的收件记录。";return;}
        if(await _owner.DisplayAlertAsync("清理收件箱",readOnly?"清理自己的所有已读收件记录？":"清理已选中的收件记录？", "清理","取消"))await vm.ClearInboxAsync(readOnly);
    }
    private async void OnRecordClicked(object sender,EventArgs e)
    {
        if(_closing||_recordingTransition||BindingContext is not NotificationsViewModel vm||!vm.CanRecordLetter)return;
        if(vm.IsRecording){await StopRecordingAsync(true);return;}
        _recordingTransition=true;
        vm.IsWorking=true;
        try
        {
            var remaining=await vm.GetRemainingAttachmentBytesAsync();
            _maxRecordingSeconds=(int)((remaining-4096)/88200);
            if(_maxRecordingSeconds<1)throw new InvalidOperationException("附件剩余空间不足，请先移除附件或提高平台上限。");
            if(await Permissions.RequestAsync<Permissions.Microphone>()!=PermissionStatus.Granted)throw new InvalidOperationException("未获得麦克风授权，无法录音。");
            if (_closing) return;
            _recordingPath=Path.Combine(FileSystem.CacheDirectory,"private-recording-"+Guid.NewGuid().ToString("N")+".wav");
            _recorder=AudioManager.Current.CreateRecorder(new AudioRecorderOptions{Encoding=Plugin.Maui.Audio.Encoding.Wav,SampleRate=44100,Channels=ChannelType.Mono,BitDepth=BitDepth.Pcm16bit});
            await _recorder.StartAsync(_recordingPath);vm.IsRecording=true;_recordingSeconds=0;
            RecordButton.Text="■";SemanticProperties.SetDescription(RecordButton,"结束录音");RecordingStatus.Text="正在录音：0 秒；结束后加入附件。";
            _recordingTimer=Dispatcher.CreateTimer();_recordingTimer.Interval=TimeSpan.FromSeconds(1);
            _recordingTimer.Tick+=async(_,_)=>
            {
                _recordingSeconds++;RecordingStatus.Text=$"正在录音：{_recordingSeconds} 秒；最多 {_maxRecordingSeconds} 秒，结束后加入附件。";
                if(_recordingSeconds>=_maxRecordingSeconds)await StopRecordingAsync(true);
            };
            _recordingTimer.Start();
        }
        catch(Exception ex){vm.ErrorMessage="录音未能开始："+ex.Message;await StopRecordingAsync(false);}
        finally{_recordingTransition=false;vm.IsWorking=false;}
    }
    private async Task StopRecordingAsync(bool attach)
    {
        if(_stoppingRecording)return;
        _stoppingRecording=true;
        _recordingTimer?.Stop();_recordingTimer=null;
        if(BindingContext is not NotificationsViewModel vm){_stoppingRecording=false;return;}
        var path=_recordingPath;_recordingPath=null;
        try
        {
            if(_recorder?.IsRecording==true)await _recorder.StopAsync();
            vm.IsRecording=false;RecordButton.Text="🎙";SemanticProperties.SetDescription(RecordButton,"开始录音");
            if(attach&&path is not null&&File.Exists(path))
            {
                await using var stream=File.OpenRead(path);
                await vm.AddAttachmentAsync($"录音-{DateTime.Now:yyyyMMdd-HHmmss}.wav",stream);
                RecordingStatus.Text="录音已结束，请在附件列表确认后发送。";
            }
        }
        catch(Exception ex){vm.ErrorMessage="录音结束失败："+ex.Message;}
        finally
        {
            vm.IsRecording=false;
            (_recorder as IDisposable)?.Dispose();
            try{if(path is not null&&File.Exists(path))File.Delete(path);}
            catch(IOException){ }
            catch(UnauthorizedAccessException){ }
            _recorder=null;
            _stoppingRecording=false;
        }
    }
    private void OnContactClicked(object sender,EventArgs e)
    {if(sender is Button{CommandParameter:string name}&&BindingContext is NotificationsViewModel vm)vm.AddRecipientCommand.Execute(name);}
    private void OnEmojiClicked(object sender,EventArgs e)
    {
        if(sender is not Button{CommandParameter:string emoji} button||BindingContext is not NotificationsViewModel vm||!vm.CanInteract)return;
        var reply=button.ClassId=="reply-emoji";var editor=reply?ReplyEditor:LetterEditor;
        var cursor=vm.InsertEmoji(emoji,reply,editor.CursorPosition,editor.SelectionLength);
        editor.SelectionLength=0;editor.CursorPosition=cursor;editor.Focus();
    }
    private async void OnAddPhotoClicked(object sender,EventArgs e)
    {
        if(BindingContext is not NotificationsViewModel vm||!vm.CanInteract)return;
        var choice=await _owner.DisplayActionSheetAsync("添加照片","取消",null,"从相册选择","打开相机现拍");
        if(choice=="从相册选择"){await PickAttachmentAsync(true);return;}
        if(choice!="打开相机现拍")return;
        try
        {
            if(!MediaPicker.Default.IsCaptureSupported){vm.ErrorMessage="当前设备不支持拍照，可从相册选择照片。";return;}
            var photo=await MediaPicker.Default.CapturePhotoAsync(new MediaPickerOptions{Title="拍摄私信照片"});
            if(photo is null)return;
            await using var stream=await photo.OpenReadAsync();await vm.AddAttachmentAsync(photo.FileName,stream);
        }
        catch(PermissionException){vm.ErrorMessage="未获得相机授权，无法拍照。";}
        catch(FeatureNotSupportedException){vm.ErrorMessage="当前设备不支持拍照，可从相册选择照片。";}
        catch(Exception ex){vm.ErrorMessage="照片添加失败："+ex.Message;}
    }
    private async void OnAddFileClicked(object sender,EventArgs e)=>await PickAttachmentAsync(false);
    private async Task PickAttachmentAsync(bool photo)
    {
        if(BindingContext is not NotificationsViewModel vm||vm.IsWorking)return;
        try
        {
            var file=await FilePicker.Default.PickAsync(new PickOptions{PickerTitle=photo?"选择私信照片":"选择私信附件",FileTypes=photo?FilePickerFileType.Images:null});
            if(file is null)return;
            await using var stream=await file.OpenReadAsync();await vm.AddAttachmentAsync(file.FileName,stream);
        }
        catch(Exception ex){vm.ErrorMessage=ex.Message;}
    }
    private void OnRemoveAttachmentClicked(object sender,EventArgs e)
    {if(sender is Button{CommandParameter:Models.Shops.MessageAttachmentFile file}&&BindingContext is NotificationsViewModel vm)vm.RemoveAttachmentCommand.Execute(file);}
    private async void OnOpenAttachmentClicked(object sender,EventArgs e)
    {
        if(sender is not Button{CommandParameter:Models.Shops.MessageAttachmentInfo info} button||BindingContext is not NotificationsViewModel vm)return;
        button.IsEnabled=false;
        try
        {
            var path=await vm.PrepareAttachmentForOpeningAsync(info);
            if(!await Launcher.Default.OpenAsync(new OpenFileRequest("打开私信附件",new ReadOnlyFile(path))))vm.ErrorMessage="未找到可打开此附件的应用。";
        }
        catch(Exception ex){vm.ErrorMessage=ex.Message;}
        finally{button.IsEnabled=true;}
    }
    public NotificationsContentView(NotificationsViewModel viewModel, Page owner)
    {
        _owner = owner;
        BindingContext=viewModel;
        InitializeComponent();
        SizeChanged+=(_,_)=>{if(Height>0)LetterComposeLayout.HeightRequest=Math.Max(160,Height-(MailboxToolbar.IsVisible?180:112));};
        viewModel.PropertyChanged+=(_,e)=>
        {
            if(e.PropertyName==nameof(NotificationsViewModel.HasConversation)&&viewModel.HasConversation)
                Dispatcher.DispatchDelayed(TimeSpan.FromMilliseconds(80),async()=>
                {
                    if (!_closing && MessagesScroll.Handler is not null)
                        await MessagesScroll.ScrollToAsync(ConversationPanel, ScrollToPosition.Start, false);
                });
        };
    }
    private async void OnOpenMessageClicked(object sender,EventArgs e)
    {
        if(sender is Button{CommandParameter:Models.Shops.PlatformMessage message}&&BindingContext is NotificationsViewModel vm)
        {
            if (OpenUnifiedConversation is { } open) await open(message.ThreadId);
            else await vm.OpenCommand.ExecuteAsync(message);
        }
    }
    internal void ShowEmbedded(bool compose, bool selectedThread)
    {
        MailboxToolbar.IsVisible = false;
        ComposerArea.IsVisible = !selectedThread;
        InboxArea.IsVisible = SentArea.IsVisible = !compose && !selectedThread;
    }

    internal void Resume() => _closing = false;

    internal async Task StopAsync()
    {
        _closing = true;
        if (BindingContext is not NotificationsViewModel vm) return;
        await StopRecordingAsync(false);
        try
        {
            if (vm.SendCommand.ExecutionTask is { IsCompleted: false } send) await send;
            if (vm.ReplyCommand.ExecutionTask is { IsCompleted: false } reply) await reply;
            await vm.SaveDraftLocallyAsync();
        }
        catch (Exception ex) { vm.ErrorMessage = ex.Message; }
        finally { vm.Stop(); }
    }
}
