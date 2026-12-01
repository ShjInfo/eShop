using eShop.ClientApp.Services.Shops;
using eShop.Festivals;

namespace eShop.ClientApp.Views;
public sealed class PlatformFestivalView : ContentPage
{
    private readonly ShopRegistrationService _service;
    private readonly Picker _list=new(){Title="选择节日",AutomationId="FestivalCalendarList"};
    private readonly Entry _name=new(){MaxLength=24},_category=new(){MaxLength=30},_lunar=new(){MaxLength=60},_headline=new(){MaxLength=40},_invitation=new(){MaxLength=40},_search=new(){MaxLength=80};
    private readonly Editor _description=new(){MaxLength=600,AutoSize=EditorAutoSizeOption.TextChanges,MinimumHeightRequest=85};
    private readonly DatePicker _date=new(){MinimumDate=new DateTime(2020,1,1),MaximumDate=new DateTime(2100,12,31),Format="yyyy-MM-dd"};
    private readonly Stepper _lead=new(){Minimum=0,Maximum=366,Increment=1};
    private readonly Label _leadText=new(){FontSize=12},_message=new(){FontSize=12,AutomationId="FestivalEditorState"};
    private readonly Picker _theme=new(){ItemsSource=PlatformFestivalRules.Themes},_icon=new(){ItemsSource=PlatformFestivalRules.Icons},_animation=new(){ItemsSource=PlatformFestivalRules.Animations},_font=new(){ItemsSource=new[]{"modern","classic"}};
    private readonly Switch _enabled=new(),_mark=new(),_scene=new();
    private readonly WebView _preview=new(){HeightRequest=440,AutomationId="FestivalCreativePreview"};
    private FestivalEditor[] _items=[];private FestivalEditor _current;private bool _loading,_busy;
    private CancellationTokenSource _scope=new();
    public PlatformFestivalView(ShopRegistrationService service)
    {
        _service=service;Title="节日日历与街图创作";
        _preview.Navigating+=(_,args)=>{if(args.Url.StartsWith("https://festival.local/map",StringComparison.Ordinal))args.Cancel=true;};
        var stack=new VerticalStackLayout{Padding=16,Spacing=9};
        void Field(string label,View value){stack.Add(new Label{Text=label,FontSize=14});stack.Add(value);}
        var add=new Button{Text="新增节日",FontSize=14};add.Clicked+=(_,_)=>Edit(new(new(Guid.NewGuid(),"",DateOnly.FromDateTime(DateTime.UtcNow.AddHours(8)),"","",""),null,0,DateTimeOffset.UtcNow));
        stack.Add(_list);stack.Add(add);stack.Add(_message);
        Field("节日名称",_name);Field("日期（北京时间）",_date);Field("类别",_category);Field("农历／节气",_lunar);Field("民俗与节日介绍",_description);
        Field("问候标题",_headline);Field("发现入口文案",_invitation);Field("附近好物搜索关键词",_search);Field("提前展示天数",_lead);stack.Add(_leadText);
        Field("主题：素青／节日红／秋日金／冬日蓝",_theme);Field("节日图标",_icon);Field("动效：静态／微光／轻浮",_animation);Field("字体：现代／宋韵",_font);
        Field("启用展示",_enabled);Field("平台图标使用节日装饰（店铺Logo不变）",_mark);Field("街景使用节日主题",_scene);
        var preview=new Button{Text="创作预览",FontSize=14,AutomationId="FestivalPreview"};preview.Clicked+=(_,_)=>{try{Preview();}catch(Exception e){_message.Text=e.Message;}};
        var save=new Button{Text="保存草稿",FontSize=14,AutomationId="FestivalSaveDraft"};save.Clicked+=async(_,_)=>await Save(false);
        var publish=new Button{Text="发布至街图",FontSize=14,AutomationId="FestivalPublish"};publish.Clicked+=async(_,_)=>await Save(true);
        stack.Add(preview);stack.Add(_preview);stack.Add(save);stack.Add(publish);
        stack.Add(new Label{Text="初始资料来自2026年度中国节日日历。保存草稿不会改变街图；发布后按真实日期和提前展示天数生效。节日日历不改变各店作息。",FontSize=12});
        Content=new ScrollView{Content=stack};AdminNavigationHost.WrapChild(this,"festival-calendar");
        _lead.ValueChanged+=(_,_)=>_leadText.Text=$"提前 {_lead.Value:0} 天";
        _list.SelectedIndexChanged+=(_,_)=>{if(!_loading&&_list.SelectedIndex>=0)Edit(_items[_list.SelectedIndex]);};
    }
    protected override async void OnAppearing()
    {
        base.OnAppearing();_scope.Dispose();_scope=new();
        try{_items=await _service.GetFestivalEditorsAsync(_scope.Token);_loading=true;_list.ItemsSource=_items.Select(x=>$"{x.Draft.Date:yyyy-MM-dd} · {x.Draft.Name}").ToArray();_list.SelectedIndex=Array.FindIndex(_items,x=>x.Draft.Date>=DateOnly.FromDateTime(DateTime.UtcNow.AddHours(8)));if(_list.SelectedIndex<0&&_items.Length>0)_list.SelectedIndex=0;_loading=false;if(_list.SelectedIndex>=0)Edit(_items[_list.SelectedIndex]);}
        catch(Exception e){_message.Text=e.Message;}
    }
    protected override void OnDisappearing(){_scope.Cancel();base.OnDisappearing();}
    private void Edit(FestivalEditor item)
    {
        _current=item;var d=item.Draft;_name.Text=d.Name;_date.Date=d.Date.ToDateTime(TimeOnly.MinValue);_category.Text=d.Category;_lunar.Text=d.LunarText;_description.Text=d.Description;_headline.Text=d.Headline;_invitation.Text=d.Invitation;_search.Text=d.SearchTerm;_lead.Value=d.LeadDays;
        _theme.SelectedItem=d.Theme;_icon.SelectedItem=d.Icon;_animation.SelectedItem=d.Animation;_font.SelectedItem=d.Typography;_enabled.IsToggled=d.Enabled;_mark.IsToggled=d.ChangePlatformMark;_scene.IsToggled=d.ChangeStreetScene;
        _message.Text=$"版本 {item.Revision} · "+(item.Published is null?"未发布":"已有发布版本；编辑内容先存为草稿");Preview();
    }
    private PlatformFestival Draft()=>new(_current?.Draft.Id??Guid.NewGuid(),_name.Text??"",DateOnly.FromDateTime(_date.Date??DateTime.Today),_category.Text??"",_lunar.Text??"",_description.Text??"",_enabled.IsToggled,(int)_lead.Value,_theme.SelectedItem?.ToString()??"jade",_icon.SelectedItem?.ToString()??"lantern",_headline.Text??"",_invitation.Text??"",_search.Text??"",_animation.SelectedItem?.ToString()??"none",_font.SelectedItem?.ToString()??"modern",_mark.IsToggled,_scene.IsToggled);
    private void Preview(){var draft=Draft();if(string.IsNullOrWhiteSpace(draft.Name))draft=draft with{Name="节日名称"};_preview.Source=new HtmlWebViewSource{Html=FestivalPresentation.PreviewHtml(draft,DateOnly.FromDateTime(DateTime.UtcNow.AddHours(8))),BaseUrl="https://festival.local/"};}
    private async Task Save(bool publish)
    {
        if(_busy)return;_busy=true;
        try{var draft=Draft();PlatformFestivalRules.Validate(draft);if(publish&&!await DisplayAlertAsync("发布节日配置",$"{draft.Name} · {draft.Date:yyyy-MM-dd}\n发布后按展示期限用于三端街图。", "发布","返回"))return;
            var result=await _service.SaveFestivalAsync(new(_current?.Revision??0,draft,publish),_scope.Token);_current=result;
            var index=Array.FindIndex(_items,x=>x.Draft.Id==draft.Id);if(index>=0)_items[index]=result;else _items=[.._items,result];
            _message.Text=publish?"已发布，三端街图下次刷新读取新配置。":"草稿已保存，街图继续使用原发布版本。";
        }catch(Exception e){_message.Text=e.Message;}finally{_busy=false;}
    }
}
