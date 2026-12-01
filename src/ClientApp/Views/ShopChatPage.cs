using eShop.Chat;
using eShop.ClientApp.Services.Identity;
using eShop.ClientApp.Services.Shops;
namespace eShop.ClientApp.Views;

public class ShopChatPage : ContentPage
{
    private readonly ShopRegistrationService service;
    private readonly CustomerContext customers;
    private readonly CustomerContext.Scope scope;
    private Guid conversation;
    private readonly int shop,product;
    private readonly string productName;
    private readonly VerticalStackLayout messages=new(){Spacing=12};
    private readonly VerticalStackLayout candidates=new(){Spacing=12};
    private readonly ScrollView scroll;
    private readonly Editor editor=new(){Placeholder="输入消息…",MaxLength=4000,HeightRequest=86,FontSize=14};
    private readonly Label title=new(){FontSize=16,FontAttributes=FontAttributes.Bold},status=new(){FontSize=12},connection=new(){FontSize=11,Text="正在连接…"},fileNames=new(){FontSize=11};
    private readonly Button send,attach,older;
    private readonly List<ChatUpload> files=[];
    private readonly SortedDictionary<long,ChatMessage> history=[];
    private readonly Dictionary<long,Border> bubbles=[];
    private readonly Dictionary<Guid,long> candidateVersions=[];
    private readonly SemaphoreSlim draftGate=new(1,1);
    private CancellationTokenSource lifetime,autosave;
    private ChatDraft draft;
    private ChatSend pending;
    private ChatSnapshot snapshot;
    private bool loading,sending,restoring,productSent;
    public ShopChatPage(ShopRegistrationService service,CustomerContext customers,CustomerContext.Scope scope,Guid conversation=default,int shop=0,int product=0,string productName=null)
    {
        this.service=service;this.customers=customers;this.scope=scope;this.conversation=conversation;this.shop=shop;this.product=product;this.productName=productName;Title="实时聊天";
        send=ActionButton("发送",SendAsync);attach=ActionButton("添加附件",AttachAsync);older=ActionButton("加载更早消息",OlderAsync);older.IsVisible=false;
        var close=new Button{Text=product>0?"返回商品":"×",FontSize=13,MinimumHeightRequest=44};
        close.Clicked+=async(_,_)=>await CloseAsync();
        var heading=new Grid{ColumnDefinitions=[new(GridLength.Star),new(GridLength.Auto)],Padding=new Thickness(14,8)};
        var headingText=new VerticalStackLayout{Children={title,connection}};
        if(product>0)headingText.Add(new Label{Text=$"咨询商品：{productName ?? $"#{product}"}",FontSize=12});
        heading.Add(headingText);heading.Add(close,1);
        var addressToggle=ActionButton("收货信息候选 ▾",()=>{candidates.IsVisible=!candidates.IsVisible;return Task.CompletedTask;});candidates.IsVisible=false;
        var timeline=new VerticalStackLayout{Spacing=12,Padding=12,Children={older,messages,addressToggle,candidates}};
        scroll=new ScrollView{Content=timeline};
        var clearFiles=ActionButton("清除附件",()=>{if(pending is not null)throw new InvalidOperationException("请先核对上次发送结果。");files.Clear();fileNames.Text="";return Task.CompletedTask;});
        var actions=new HorizontalStackLayout{Spacing=8,Children={attach,clearFiles,send}};
        var compose=new VerticalStackLayout{Padding=12,Spacing=5,Children={status,fileNames,editor,actions}};
        var grid=new Grid{RowDefinitions=[new(GridLength.Auto),new(GridLength.Star),new(GridLength.Auto)],MaximumWidthRequest=1100,HorizontalOptions=LayoutOptions.Fill,BackgroundColor=Color.FromArgb("#F6F8F7")};grid.Add(heading);grid.Add(scroll,0,1);grid.Add(compose,0,2);Content=grid;
        editor.TextChanged+=(_,_)=>{if(restoring||draft is null||pending is not null)return;autosave?.Cancel();autosave=new();_=DebounceSaveAsync(autosave.Token);};
    }
    private bool closing;
    private async Task CloseAsync()
    {
        if (closing || sending || Navigation.ModalStack.LastOrDefault() != this) return;
        closing = true;
        try
        {
            if (customers.IsCurrent(scope)) await SaveDraftAsync();
            if (Navigation.ModalStack.LastOrDefault() == this) await Navigation.PopModalAsync();
        }
        catch (OperationCanceledException) { }
        catch (Exception error) when (error is HttpRequestException or IOException or InvalidOperationException)
        {
            status.Text = "暂时无法返回，请重试：" + error.Message;
        }
        finally { closing = false; }
    }
    protected override bool OnBackButtonPressed()
    {
        _ = CloseAsync();
        return true;
    }
    private Button ActionButton(string text,Func<Task> action)
    {
        var button=new Button{Text=text,FontSize=13,MinimumHeightRequest=42,CornerRadius=9};
        button.Clicked+=async(_,_)=>{button.IsEnabled=false;try{EnsureCurrent();await action();}catch(OperationCanceledException){}catch(Exception e)when(e is HttpRequestException or IOException or InvalidOperationException){status.Text=e.Message;}finally{button.IsEnabled=true;}};return button;
    }
    private void EnsureCurrent(){if(lifetime?.IsCancellationRequested!=false||!customers.IsCurrent(scope)){messages.Clear();candidates.Clear();editor.Text="";throw new InvalidOperationException("账号已变更或会话已关闭，请重新打开。");}}
    protected override void OnAppearing(){base.OnAppearing();customers.Changed+=AccountChanged;lifetime=new();_=StartAsync(lifetime.Token);}
    protected override void OnDisappearing(){customers.Changed-=AccountChanged;autosave?.Cancel();lifetime?.Cancel();base.OnDisappearing();}
    private void AccountChanged(){if(!customers.IsCurrent(scope))MainThread.BeginInvokeOnMainThread(()=>{lifetime?.Cancel();autosave?.Cancel();messages.Clear();candidates.Clear();editor.Text="";editor.IsEnabled=send.IsEnabled=attach.IsEnabled=false;status.Text="账号已变更，请重新打开会话。";});}
    private async Task StartAsync(CancellationToken ct)
    {
        try{
            EnsureCurrent();if(conversation==Guid.Empty)conversation=await service.OpenChatAsync(shop,ct);EnsureCurrent();
            if(draft is null){draft=await service.ChatDraftAsync(conversation,ct);EnsureCurrent();restoring=true;editor.Text=draft.Text;restoring=false;}
            await RefreshAsync();
            await service.WatchChatsAsync(()=>MainThread.InvokeOnMainThreadAsync(RefreshAsync),online=>MainThread.BeginInvokeOnMainThread(()=>{if(!ct.IsCancellationRequested)connection.Text=online?"实时连接":"重新连接中，消息已保存";}),ct);
        }catch(OperationCanceledException){}catch(Exception e)when(e is HttpRequestException or IOException or InvalidOperationException){status.Text=e.Message;}
    }
    private async Task RefreshAsync()
    {
        if(loading||sending)return;loading=true;
        try{
            EnsureCurrent();var value=await service.ChatAsync(conversation,null,lifetime.Token);EnsureCurrent();snapshot=value;
            var nearBottom=history.Count==0||scroll.ScrollY+scroll.Height>=scroll.ContentSize.Height-100;
            var floor=value.Messages.Length>0?value.Messages[0].Sequence:long.MinValue;var returned=value.Messages.Select(m=>m.Sequence).ToHashSet();
            foreach(var key in history.Keys.Where(key=>key>=floor&&!returned.Contains(key)).ToArray())history.Remove(key);
            title.Text=value.Conversation.ShopName+" · "+(value.Conversation.IsCustomer?"店主":value.Conversation.CustomerName);
            foreach(var message in value.Messages)history[message.Sequence]=message;
            RenderMessages();older.IsVisible=value.HasMore;
            foreach(var candidate in value.Addresses)RenderCandidate(candidate);
            if(nearBottom)Dispatcher.DispatchDelayed(TimeSpan.FromMilliseconds(80),async()=>{if(lifetime?.IsCancellationRequested==false&&customers.IsCurrent(scope))await scroll.ScrollToAsync(messages,ScrollToPosition.End,false);});
            if(value.Messages.Length>0)await service.ReadChatAsync(conversation,value.Messages[^1].Sequence,lifetime.Token);
        }catch(OperationCanceledException){}catch(Exception e)when(e is HttpRequestException or IOException or InvalidOperationException){status.Text=e.Message;}
        finally{loading=false;}
    }
    private void RenderMessages()
    {
        foreach(var key in bubbles.Keys.Where(key=>!history.ContainsKey(key)).ToArray()){messages.Remove(bubbles[key]);bubbles.Remove(key);}
        var position=0;
        foreach(var m in history.Values){
            var stamp=$"{m.FromName} · {m.CreatedOnUtc.ToLocalTime():MM-dd HH:mm}{(!m.IsIncoming?(m.IsRead?" · 已读":" · 已发送"):"")}";
            if(bubbles.TryGetValue(m.Sequence,out var existing)){((Label)((VerticalStackLayout)existing.Content).Children[0]).Text=stamp;position++;continue;}
            var body=new VerticalStackLayout{Spacing=6,Padding=12};
            body.Add(new Label{Text=stamp,FontSize=12,TextColor=Colors.Gray});
            if(!string.IsNullOrWhiteSpace(m.Text))body.Add(new Label{Text=m.Text,FontSize=14,LineBreakMode=LineBreakMode.WordWrap});
            foreach(var file in m.Attachments){
                body.Add(ActionButton("附件："+file.FileName,async()=>{
                    var saved=await service.GetAttachmentAsync(file.Id,lifetime.Token);EnsureCurrent();
                    var safe=Path.GetFileName(file.FileName);if(string.IsNullOrWhiteSpace(safe))safe="附件";
                    var extension=Path.GetExtension(safe).ToLowerInvariant();
                    if(!new[]{".png",".jpg",".jpeg",".gif",".webp",".pdf",".txt",".csv",".docx",".xlsx",".pptx"}.Contains(extension))throw new InvalidOperationException("此类型附件请在网页端下载查看。");
                    if(extension is ".png" or ".jpg" or ".jpeg" or ".gif" or ".webp"){
                        var preview=new ContentPage{Title=file.FileName};var dismiss=new Button{Text="关闭"};dismiss.Clicked+=async(_,_)=>await Navigation.PopModalAsync();
                        var layout=new Grid{RowDefinitions=[new(GridLength.Auto),new(GridLength.Star)],Padding=12};layout.Add(dismiss);layout.Add(new Image{Aspect=Aspect.AspectFit,Source=ImageSource.FromStream(()=>new MemoryStream(saved.Content,false))},0,1);preview.Content=layout;await Navigation.PushModalAsync(preview);return;
                    }
                    var path=Path.Combine(FileSystem.CacheDirectory,Guid.NewGuid().ToString("N")+"-"+safe);await File.WriteAllBytesAsync(path,saved.Content,lifetime.Token);EnsureCurrent();
                    await Launcher.Default.OpenAsync(new OpenFileRequest("查看聊天附件",new ReadOnlyFile(path)));
                }));
                if(file.FileName.EndsWith(".png",StringComparison.OrdinalIgnoreCase)||file.FileName.EndsWith(".jpg",StringComparison.OrdinalIgnoreCase)||file.FileName.EndsWith(".jpeg",StringComparison.OrdinalIgnoreCase))body.Add(ActionButton("识别图片收货信息",()=>RecognizeAsync(m.Id,file.Id)));
            }
            if(!string.IsNullOrWhiteSpace(m.Text))body.Add(ActionButton("识别文字收货信息",()=>RecognizeAsync(m.Id,null)));
            var bubble=new Border{Content=body,Stroke=Color.FromArgb("#DCE7E0"),StrokeShape=new Microsoft.Maui.Controls.Shapes.RoundRectangle{CornerRadius=12},BackgroundColor=Color.FromArgb(m.IsIncoming?"#FFFFFF":"#E3F2E7"),HorizontalOptions=m.IsIncoming?LayoutOptions.Start:LayoutOptions.End,MaximumWidthRequest=600};
            bubbles[m.Sequence]=bubble;messages.Insert(position++,bubble);
        }
    }
    private async Task OlderAsync(){EnsureCurrent();if(history.Count==0)return;var value=await service.ChatAsync(conversation,history.Keys.First(),lifetime.Token);EnsureCurrent();foreach(var m in value.Messages)history[m.Sequence]=m;RenderMessages();older.IsVisible=value.HasMore;}
    private async Task RecognizeAsync(Guid message,Guid? attachment)
    {
        if(!await DisplayAlertAsync("识别收货信息","仅识别所选消息。图片由平台本地识别，结果先作为候选，客户核对并确认订单后才会应用。","开始识别","取消"))return;
        EnsureCurrent();var candidate=await service.RecognizeChatAddressAsync(conversation,new(message,attachment,true),lifetime.Token);EnsureCurrent();RenderCandidate(candidate);candidates.IsVisible=true;
    }
    private void RenderCandidate(ChatAddressCandidate c)
    {
        if(candidateVersions.TryGetValue(c.Id,out var version)&&version==c.Revision)return;candidateVersions[c.Id]=c.Revision;
        var prior=candidates.Children.OfType<Border>().FirstOrDefault(n=>Equals(n.BindingContext,c.Id));if(prior is not null)candidates.Remove(prior);
        var name=new Entry{Text=c.Fields.Recipient,Placeholder="收货人"};var phone=new Entry{Text=c.Fields.Phone,Placeholder="联系电话",Keyboard=Keyboard.Telephone};var address=new Editor{Text=c.Fields.Address,Placeholder="完整收货地址",AutoSize=EditorAutoSizeOption.TextChanges,MinimumHeightRequest=80};
        ChatAddressFields Fields()=>new(name.Text??"",phone.Text??"",address.Text??"");
        var body=new VerticalStackLayout{Spacing=8,Padding=12,Children={new Label{Text=c.State=="Applied"?"已确认用于订单":"待核对的收货信息",FontAttributes=FontAttributes.Bold},new Label{Text=c.Warning,FontSize=12},name,phone,address}};
        body.Add(ActionButton("查看来源消息",async()=>{var source=history.Values.FirstOrDefault(m=>m.Id==c.MessageId);if(source is null){status.Text="请加载更早消息查看来源。";return;}await DisplayAlertAsync("来源消息",source.Text+(c.AttachmentId.HasValue?"\n来源包含图片，请在消息中查看附件。":""),"关闭");}));
        if(c.State=="Applied"){name.IsEnabled=phone.IsEnabled=address.IsEnabled=false;}
        else{
            body.Add(ActionButton("保存核对后的候选",async()=>{var value=await service.EditChatAddressAsync(conversation,c.Id,new(c.Revision,Fields()),lifetime.Token);EnsureCurrent();RenderCandidate(value);}));
            if(!snapshot.Conversation.IsCustomer)body.Add(new Label{Text="由客户本人选择订单并确认应用。",FontSize=12});
            else{
                var picker=new Picker{Title="请选择尚未发货的本店配送订单",ItemDisplayBinding=new Binding(nameof(ChatOrder.OrderNumber))};var original=new Label{FontSize=12};var confirm=new CheckBox();
                picker.SelectedIndexChanged+=(_,_)=>{confirm.IsChecked=false;original.Text=picker.SelectedItem is ChatOrder row?"原收货信息："+ChatAddressDisplay.Format(row.ShippingAddress):"";};
                body.Add(ActionButton("选择可修改的订单",async()=>{var orders=await service.ChatOrdersAsync(conversation,lifetime.Token);EnsureCurrent();picker.ItemsSource=orders;if(orders.Length==0)original.Text="暂无可修改的配送订单。";}));
                body.Add(picker);body.Add(original);body.Add(new HorizontalStackLayout{Children={confirm,new Label{Text="已核对新旧地址，确认用于所选订单",FontSize=12,VerticalTextAlignment=TextAlignment.Center}}});
                body.Add(ActionButton("确认用于订单",async()=>{
                    if(picker.SelectedItem is not ChatOrder order||!confirm.IsChecked)throw new InvalidOperationException("请选择订单并勾选核对确认。");
                    var fields=Fields();if(!await DisplayAlertAsync("确认更新订单收货信息",$"{order.OrderNumber}\n{fields.Recipient}\n{fields.Phone}\n{fields.Address}","确认更新","取消"))return;EnsureCurrent();
                    var result=await service.ApplyChatAddressAsync(conversation,c.Id,new(c.Revision,fields,order.Id,order.Revision,true),lifetime.Token);EnsureCurrent();status.Text="订单收货信息已更新，回执已保存。";await RefreshAsync();
                }));
            }
        }
        candidates.Add(new Border{Content=body,BindingContext=c.Id,Stroke=Colors.LightGray,BackgroundColor=Colors.White});
    }
    private async Task AttachAsync()
    {
        if(pending is not null)throw new InvalidOperationException("请先核对上次发送结果，按原内容重试。");
        var picked=await FilePicker.Default.PickMultipleAsync(new PickOptions{PickerTitle="选择聊天附件（最多6个）"});EnsureCurrent();
        foreach(var file in picked){if(files.Count>=6)throw new InvalidOperationException("附件最多6个。");await using var stream=await file.OpenReadAsync();using var memory=new MemoryStream();var buffer=new byte[8192];int count;while((count=await stream.ReadAsync(buffer,lifetime.Token))>0){if(memory.Length+count+files.Sum(f=>f.Content.Length)>20*1024*1024)throw new InvalidOperationException("附件总大小不能超过20MB。");await memory.WriteAsync(buffer.AsMemory(0,count),lifetime.Token);}files.Add(new(file.FileName,memory.ToArray()));}
        fileNames.Text=string.Join("、",files.Select(f=>f.FileName))+"（附件需在当前窗口发送）";
    }
    private async Task DebounceSaveAsync(CancellationToken ct){try{await Task.Delay(900,ct);EnsureCurrent();await SaveDraftAsync();}catch(OperationCanceledException){}catch(Exception e)when(e is HttpRequestException or InvalidOperationException){status.Text="草稿尚未保存："+e.Message;}}
    private async Task SaveDraftAsync()
    {
        if(draft is null||sending)return;await draftGate.WaitAsync();try{EnsureCurrent();var text=editor.Text??"";draft=await service.SaveChatDraftAsync(conversation,draft with{Text=text,RequestId=pending?.Id??(draft.Text==text?draft.RequestId:Guid.NewGuid())},lifetime.Token);EnsureCurrent();}finally{draftGate.Release();}
    }
    private async Task SendAsync()
    {
        if(sending||draft is null)return;EnsureCurrent();if(pending is null&&string.IsNullOrWhiteSpace(editor.Text)&&files.Count==0)throw new InvalidOperationException("请输入消息或选择附件。");autosave?.Cancel();await SaveDraftAsync();sending=true;editor.IsEnabled=attach.IsEnabled=false;
        try{
            pending??=new(draft.RequestId,(product>0&&!productSent?$"关于商品：{productName}（商品 #{product}）\n":"")+(editor.Text??""),files.ToArray(),product>0?product:null);
            await service.SendChatAsync(conversation,pending,lifetime.Token);EnsureCurrent();pending=null;productSent=true;files.Clear();fileNames.Text="";restoring=true;editor.Text="";restoring=false;
            draft=await service.SaveChatDraftAsync(conversation,draft with{Text="",RequestId=Guid.NewGuid()},lifetime.Token);status.Text="已发送";
        }catch(ChatRequestException e)when((int)e.Status is >=400 and <500){pending=null;status.Text=e.Message;}
        catch(Exception e)when(e is HttpRequestException or IOException or InvalidOperationException or OperationCanceledException){status.Text=pending is null?"消息已发送；草稿更新未完成，请刷新核对。":"发送结果未确认，内容已保留，可按原内容重试。";}
        finally{sending=false;editor.IsEnabled=attach.IsEnabled=pending is null;}
        await RefreshAsync();await scroll.ScrollToAsync(messages,ScrollToPosition.End,false);
    }
}
