using eShop.ClientApp.Models.Shops;
using eShop.ClientApp.Services.Shops;

namespace eShop.ClientApp.Views;

public sealed class MessageSettingsView : ContentPage
{
    private readonly IPlatformMessageService _service;
    private readonly Entry _limit=new(){Keyboard=Keyboard.Numeric,Placeholder="5"};
    private readonly Label _message=new(){LineBreakMode=LineBreakMode.WordWrap};
    private readonly Button _save=new(){Text="保存设置",BackgroundColor=Color.FromArgb("00867D"),TextColor=Colors.White};
    public MessageSettingsView(IPlatformMessageService service)
    {
        _service=service;Title="私信设置";
        _save.Clicked+=async(_,_)=>await SaveAsync();
        Content=new ScrollView{Content=new VerticalStackLayout{Padding=24,Spacing=16,MaximumWidthRequest=760,Children={
            new Label{Text="每封私信的附件总大小上限（MB）"},_limit,
            new Label{Text="默认 5 MB，可设置为 1 至 20 MB。照片与文件合并计算；设置保存后立即用于新的发送，已有附件仍可打开。",LineBreakMode=LineBreakMode.WordWrap},_save,_message}}};
        AdminNavigationHost.WrapChild(this,"message-settings");
    }
    protected override async void OnAppearing()
    {
        base.OnAppearing();_save.IsEnabled=false;
        try{_limit.Text=((await _service.GetMessageSettingsAsync(CancellationToken.None)).MaxAttachmentBytes/1048576d).ToString("0.##");}
        catch(Exception ex){_message.Text=ex.Message;}
        finally{_save.IsEnabled=true;}
    }
    private async Task SaveAsync()
    {
        if(!double.TryParse(_limit.Text,out var mb)||!double.IsFinite(mb)||mb is <1 or >20){_message.Text="请填写 1 至 20 MB 之间的大小。";return;}
        _save.IsEnabled=false;
        try{await _service.SetMessageSettingsAsync(new MessageSettings((long)(mb*1048576)),CancellationToken.None);_message.Text="私信附件大小上限已保存。";}
        catch(Exception ex){_message.Text=ex.Message;}
        finally{_save.IsEnabled=true;}
    }
}
