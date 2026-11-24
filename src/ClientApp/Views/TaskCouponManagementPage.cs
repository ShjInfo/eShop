using System.Globalization;
using eShop.ClientApp.Services.Shops;
using eShop.StoreCommerce;

namespace eShop.ClientApp.Views;

internal sealed class TaskCouponManagementPage : ContentPage
{
    private static readonly string[] Kinds = ["sign_in","first_order","review","invite","order_count","spend_amount"];
    private static readonly string[] Periods = ["once","daily","weekly","monthly"];
    private readonly ShopRegistrationService _service;
    private readonly int _shop;
    private readonly ScrollView _scroll = new();
    private readonly VerticalStackLayout _list = new() { Spacing=10 };
    private readonly VerticalStackLayout _form = new() { Spacing=6 };
    private readonly Label _message = new() { AutomationId="TaskOwnerMessage" };
    private StoreOwnerCoupon[] _coupons = [];
    private bool _busy;

    internal TaskCouponManagementPage(ShopRegistrationService service,int shop)
    {
        PageContextHeader.SetOperationsShop(this,shop);
        _service=service;
        _shop=shop;
        Title="任务与券模板";
        var bar=new FlexLayout { Wrap=Microsoft.Maui.Layouts.FlexWrap.Wrap };
        bar.Children.Add(Action("刷新", "TaskOwnerRefresh", LoadAsync));
        bar.Children.Add(Action("新建任务","TaskOwnerAdd",()=>{ EditTask(null); return Task.CompletedTask; }));
        bar.Children.Add(Action("新建券模板","TaskOwnerAddCoupon",()=>{ EditCoupon(null); return Task.CompletedTask; }));
        bar.Children.Add(Action("返回","TaskOwnerClose",async()=>await Navigation.PopModalAsync()));
        _scroll.Content=new VerticalStackLayout { Padding=24,Spacing=12,Children={
            Heading("任务与券模板"),bar,_message,_form,_list
        } };
        Content=_scroll;
    }

    protected override async void OnAppearing()
    {
        base.OnAppearing();
        await RunAsync(LoadAsync);
    }

    private Button Action(string title,string id,Func<Task> action)
    {
        var button=new Button {Text=title,AutomationId=id,HorizontalOptions=LayoutOptions.Start,
            BorderColor=Color.FromArgb("#26834A"),BorderWidth=1,CornerRadius=8,MinimumHeightRequest=44,Margin=new Thickness(0,0,8,6)};
        button.SetAppThemeColor(Button.BackgroundColorProperty,Colors.White,Color.FromArgb("#26332B"));
        button.SetAppThemeColor(Button.TextColorProperty,Color.FromArgb("#183D28"),Colors.White);
        button.Clicked+=async(_,_)=>await RunAsync(action);
        return button;
    }

    private async Task RunAsync(Func<Task> action)
    {
        if(_busy)return;
        _busy=true;
        _message.Text="";
        try { await action(); }
        catch(Exception ex) { _message.Text=ex.Message; }
        finally { _busy=false; }
    }

    private async Task LoadAsync()
    {
        var tasks=await _service.ReadOwnerTasksAsync(_shop,default);
        _coupons=await _service.ReadOwnerCouponsAsync(_shop,default);
        _list.Children.Clear();
        _list.Children.Add(Heading("任务"));
        foreach(var row in tasks)
        {
            _list.Children.Add(new Label { Text=$"{row.Task.Name} · {row.Task.Code} · {(row.Task.Enabled?"启用":"停用")}\n{Stats(row.Issued,row.Used,row.Expired)}" });
            _list.Children.Add(Action("编辑任务","TaskOwnerEdit",async()=>{EditTask(row);await _scroll.ScrollToAsync(0,0,false);}));
        }
        _list.Children.Add(Heading("券模板"));
        foreach(var row in _coupons)
        {
            _list.Children.Add(new Label { Text=$"{row.Template.Name} · {row.Template.Code} · {(row.Template.IssuanceEnabled?"发放中":"已停发")}\n{Stats(row.Issued,row.Used,row.Expired)}" });
            _list.Children.Add(Action("编辑券模板","TaskOwnerEditCoupon",async()=>{EditCoupon(row);await _scroll.ScrollToAsync(0,0,false);}));
        }
    }

    private void EditTask(StoreOwnerTask row)
    {
        var task=row?.Task;
        _form.Children.Clear();
        _form.Children.Add(Heading(task is null?"新建任务":"编辑任务"));
        var code=Field("任务编码",task?.Code,task is null);
        var name=Field("任务名称",task?.Name);
        var kind=Choice("任务类型",["签到","首单","评价","邀请","消费次数","消费金额"],Array.IndexOf(Kinds,task?.Kind),true);
        var threshold=Field("达标门槛",task?.Threshold.ToString(CultureInfo.InvariantCulture)??"1");
        var period=Choice("周期",["一次","每日","每周","每月"],Array.IndexOf(Periods,task?.Period),true);
        var codes=_coupons.Select(c=>c.Template.Code).ToArray();
        var coupon=Choice("奖励券模板",codes,Array.IndexOf(codes,task?.CouponCode),true);
        var enabled=Toggle("启用任务",task?.Enabled??true);
        if(task is not null)_form.Children.Add(new Label {Text="已有顾客进度时，只能改名或停用。"});
        AddSave("保存任务","TaskOwnerSave",async()=>
        {
            if(kind.SelectedIndex<0||period.SelectedIndex<0||coupon.SelectedIndex<0)
                throw new FormatException("请选择任务类型、周期和奖励券模板。");
            var input=new StoreTaskInput(code.Text,name.Text,Kinds[kind.SelectedIndex],Number(threshold),
                Periods[period.SelectedIndex],codes[coupon.SelectedIndex],enabled.IsToggled);
            await _service.SaveOwnerTaskAsync(_shop,input,default);
        });
    }

    private void EditCoupon(StoreOwnerCoupon row)
    {
        var original=row?.Template;
        var editable=row is null||row.Issued==0;
        var now=DateTimeOffset.UtcNow.ToOffset(TimeSpan.FromHours(8));
        _form.Children.Clear();
        _form.Children.Add(Heading(original is null?"新建券模板":"编辑券模板"));
        var code=Field("模板编码",original?.Code,original is null);
        var name=Field("模板名称",original?.Name);
        var percentage=Toggle("百分比折扣",original?.IsPercentage??false,editable);
        var discount=Field("折扣金额或百分比",original?.Discount.ToString(CultureInfo.InvariantCulture)??"1",editable);
        var amount=Field("最低金额",original?.MinimumAmount.ToString(CultureInfo.InvariantCulture)??"0",editable);
        var units=Field("最低件数",original?.MinimumUnits.ToString(CultureInfo.InvariantCulture)??"1",editable);
        var claimLimit=Field("每人限领",original?.ClaimLimit.ToString(CultureInfo.InvariantCulture)??"1");
        var totalLimit=Field("总量（0 为不限）",original?.TotalLimit.ToString(CultureInfo.InvariantCulture)??"0");
        var products=Field("商品编号（逗号分隔，可留空）",original?.Products,editable);
        var categories=Field("分类编号（逗号分隔，可留空）",original?.Categories,editable);
        var starts=Field("开始时间（北京时间 yyyy-MM-dd HH:mm:ss）",DateText(original?.StartsOnUtc??now),editable);
        var expires=Field("到期时间（北京时间 yyyy-MM-dd HH:mm:ss）",DateText(original?.ExpiresOnUtc??now.AddDays(7)),editable);
        var issuance=Toggle("继续发放",original?.IssuanceEnabled??true);
        if(!editable)_form.Children.Add(new Label {Text="已发券的折扣、范围、门槛和有效期保持原规则。停发后，已发券仍可在有效期内使用。"});
        AddSave("保存券模板","TaskOwnerSaveCoupon",async()=>
        {
            var input=editable
                ? new StoreCouponTemplate(code.Text,name.Text,percentage.IsToggled,Number(discount),Number(amount),Integer(units),
                    Integer(claimLimit),Integer(totalLimit),products.Text,categories.Text,Date(starts),Date(expires),issuance.IsToggled,original?.Stackable??false)
                : original with {Name=name.Text,ClaimLimit=Integer(claimLimit),TotalLimit=Integer(totalLimit),IssuanceEnabled=issuance.IsToggled};
            await _service.SaveOwnerCouponAsync(_shop,original?.Code,input,default);
        });
    }

    private void AddSave(string title,string id,Func<Task> save)
    {
        _form.Children.Add(Action(title,id,async()=>
        {
            await save();
            _form.Children.Clear();
            await LoadAsync();
            _message.Text="已保存。";
        }));
        _form.Children.Add(Action("取消","TaskOwnerCancel",()=>{_form.Children.Clear();return Task.CompletedTask;}));
    }

    private Entry Field(string label,string value,bool editable=true)
    {
        _form.Children.Add(new Label {Text=label});
        var entry=new Entry {Text=value,Placeholder=label,IsReadOnly=!editable};
        _form.Children.Add(entry);
        return entry;
    }

    private Picker Choice(string label,string[] items,int selected,bool editable)
    {
        _form.Children.Add(new Label {Text=label});
        var picker=new Picker {Title=label,ItemsSource=items,SelectedIndex=selected,IsEnabled=editable};
        _form.Children.Add(picker);
        return picker;
    }

    private Switch Toggle(string label,bool enabled,bool editable=true)
    {
        var control=new Switch {IsToggled=enabled,IsEnabled=editable,AutomationId=label};
        _form.Children.Add(new HorizontalStackLayout {Spacing=8,Children={new Label {Text=label,VerticalOptions=LayoutOptions.Center},control}});
        return control;
    }

    private static Label Heading(string text)=>new() {Text=text,FontSize=22,FontAttributes=FontAttributes.Bold};
    private static string Stats(long issued,long used,long expired)=>
        $"发放 {issued} · 已核销 {used} · 过期 {expired} · 核销率 {(issued==0?0m:(decimal)used/issued):P1}";
    private static int Integer(Entry field)=>int.TryParse(field.Text,NumberStyles.None,CultureInfo.InvariantCulture,out var result)
        ? result : throw new FormatException($"请输入有效的{field.Placeholder}。");
    private static decimal Number(Entry field)=>decimal.TryParse(field.Text,NumberStyles.AllowDecimalPoint,CultureInfo.InvariantCulture,out var result)
        ? result : throw new FormatException($"请输入有效的{field.Placeholder}。");
    private static string DateText(DateTimeOffset date)=>date.ToOffset(TimeSpan.FromHours(8)).ToString("yyyy-MM-dd HH:mm:ss",CultureInfo.InvariantCulture);
    private static DateTimeOffset Date(Entry field)=>DateTimeOffset.TryParseExact(field.Text+" +08:00","yyyy-MM-dd HH:mm:ss zzz",
        CultureInfo.InvariantCulture,DateTimeStyles.None,out var result)?result:throw new FormatException("请输入有效的北京时间。");
}
