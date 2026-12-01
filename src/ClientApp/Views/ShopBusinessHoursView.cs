using eShop.ClientApp.ViewModels;
using Microsoft.Maui.Controls.Shapes;

namespace eShop.ClientApp.Views;

public sealed class ShopBusinessHoursView : ContentPageBase, IQueryAttributable
{
    private readonly ShopBusinessHoursViewModel _model;
    private bool _wrapped;
    protected override bool RefreshCurrencyOnAppearing => false;

    public ShopBusinessHoursView(ShopBusinessHoursViewModel model)
    {
        _model = model; BindingContext = model; Title = "店铺作息";
        var status = BusinessPageTypography.Body("", "BusinessHoursMessage");
        status.SetBinding(Label.TextProperty, nameof(model.Message));
        var busy = new ActivityIndicator { AutomationId = "BusinessHoursBusy" };
        busy.SetBinding(ActivityIndicator.IsRunningProperty, nameof(model.IsWorking));
        busy.SetBinding(IsVisibleProperty, nameof(model.IsWorking));
        var reload = Button("重新加载", "BusinessHoursReload");
        reload.Clicked += async (_, _) =>
        {
            if (model.IsWorking) return;
            if (model.IsDirty && !await DisplayAlertAsync("重新加载作息", "当前修改尚未保存，是否放弃修改并读取最新配置？", "重新加载", "继续编辑")) return;
            await model.ReloadAsync();
        };
        var editor = new VerticalStackLayout { Spacing = 12, AutomationId = "BusinessHoursEditor" };
        editor.SetBinding(IsVisibleProperty, nameof(model.Ready));
        editor.SetBinding(IsEnabledProperty, nameof(model.CanEdit));
        var enabled = new Switch { AutomationId = "BusinessHoursEnabled" };
        enabled.SetBinding(Switch.IsToggledProperty, nameof(model.Enabled));
        var enableRow = new Grid { ColumnDefinitions = [new(GridLength.Star), new(GridLength.Auto)], ColumnSpacing = 8 };
        enableRow.Add(BusinessPageTypography.Body("按作息时间营业")); enableRow.Add(enabled, 1);
        editor.Children.Add(enableRow);
        var zone = new Picker { Title = "选择店铺时区", FontSize = 14, AutomationId = "BusinessHoursTimeZone" };
        zone.ItemsSource = model.TimeZones;
        zone.SetBinding(Picker.SelectedItemProperty, nameof(model.TimeZoneId));
        editor.Children.Add(Field("店铺时区", zone));
        editor.Children.Add(Caption("关闭作息后沿用原营业开关。休息时仍允许浏览和下单，营业后处理。"));
        editor.Children.Add(BusinessPageTypography.Section("每周作息"));
        editor.Children.Add(Caption("选择休息、全天营业或指定时段。结束早于开始表示跨午夜；午夜零点表示营业至次日零点。"));
        var weekly = new VerticalStackLayout { Spacing = 12 };
        BindableLayout.SetItemsSource(weekly, model.Weekly);
        BindableLayout.SetItemTemplate(weekly, new DataTemplate(() => new DayView(model)));
        editor.Children.Add(weekly);
        editor.Children.Add(BusinessPageTypography.Section("指定日期例外"));
        editor.Children.Add(Caption("节假日或临时调整时添加日期。当天设置优先于每周作息和前一天跨午夜的时段。"));
        var exceptions = new VerticalStackLayout { Spacing = 12 };
        BindableLayout.SetItemsSource(exceptions, model.Exceptions);
        BindableLayout.SetItemTemplate(exceptions, new DataTemplate(() => new DayView(model)));
        editor.Children.Add(exceptions);
        var addDate = Button("添加日期例外", "BusinessHoursAddDate");
        addDate.Clicked += (_, _) => model.AddException(); editor.Children.Add(addDate);
        var save = Button("保存作息", "BusinessHoursSave");
        save.SetBinding(Microsoft.Maui.Controls.Button.CommandProperty, nameof(model.SaveCommand));
        save.SetBinding(IsEnabledProperty, nameof(model.CanSave)); editor.Children.Add(save);
        Content = new ScrollView { Content = new VerticalStackLayout { Padding = 16, Spacing = 12, MaximumWidthRequest = 900,
            HorizontalOptions = LayoutOptions.Fill, Children = { status, busy, reload, editor } } };
        TaskPageNavigation.Attach(this, "返回经营", "//Main/ShopOperations", mayLeave: MayLeaveAsync);
        model.PropertyChanged += (_, args) =>
        {
            if (args.PropertyName == nameof(model.CurrentShop) && Content is AdminNavigationHost host) host.RefreshShopHeader();
        };
    }
    private async Task<bool> MayLeaveAsync()
    {
        if (_model.IsWorking) { await DisplayAlertAsync("作息操作正在处理", "请等待操作完成后再离开。", "知道了"); return false; }
        return !_model.IsDirty || await DisplayAlertAsync("作息尚未保存", "是否离开并放弃本次未保存修改？", "离开", "继续编辑");
    }
    public void ApplyQueryAttributes(IDictionary<string, object> query)
    {
        _model.ApplyQueryAttributes(query);
        if (!_wrapped) { AdminNavigationHost.WrapChild(this, "shop-business-hours"); _wrapped = true; }
    }
    protected override void OnDisappearing() { _model.Stop(); base.OnDisappearing(); }
    private static Button Button(string text, string id) => new() { Text = text, AutomationId = id, FontSize = 14, MinimumHeightRequest = 44,
        HorizontalOptions = LayoutOptions.Start, Padding = new Thickness(12, 8), CornerRadius = 8 };
    private static Label Caption(string text) => new() { Text = text, FontSize = 12, TextColor = Colors.Gray, LineBreakMode = LineBreakMode.WordWrap };
    private static VerticalStackLayout Field(string text, View input) => new() { Spacing = 4, Children = { BusinessPageTypography.Body(text), input } };

    private sealed class DayView(ShopBusinessHoursViewModel model) : ContentView
    {
        protected override void OnBindingContextChanged()
        {
            base.OnBindingContextChanged();
            if (BindingContext is not BusinessHoursDayEditor day) { Content = null; return; }
            var body = new VerticalStackLayout { Spacing = 8 };
            body.Children.Add(BusinessPageTypography.Section(day.Name));
            if (day.IsException)
            {
                var date = new DatePicker { Format = "yyyy年M月d日", FontSize = 14, AutomationId = "BusinessHoursExceptionDate" };
                date.SetBinding(DatePicker.DateProperty, nameof(day.Date));
                body.Children.Add(Field("日期", date));
            }
            var mode = new Picker { ItemsSource = BusinessHoursDayEditor.Modes, Title = "营业安排", FontSize = 14,
                AutomationId = day.IsException ? "BusinessHoursExceptionMode" : $"BusinessHoursDay{day.DayOfWeek}Mode" };
            mode.SetBinding(Picker.SelectedIndexProperty, nameof(day.Mode)); body.Children.Add(mode);
            var periods = new VerticalStackLayout { Spacing = 10 };
            periods.SetBinding(IsVisibleProperty, nameof(day.HasPeriods));
            var rows = new VerticalStackLayout { Spacing = 10 };
            BindableLayout.SetItemsSource(rows, day.Periods);
            BindableLayout.SetItemTemplate(rows, new DataTemplate(() => Period(day)));
            periods.Children.Add(rows);
            var add = Button("添加营业时段", "BusinessHoursAddPeriod");
            add.Clicked += async (_, _) => { try { day.AddPeriod(); } catch (InvalidOperationException error) { await FindParentPage(this).DisplayAlertAsync("营业时段", error.Message, "知道了"); } };
            periods.Children.Add(add); body.Children.Add(periods);
            if (day.IsException)
            {
                var remove = Button("删除日期例外", "BusinessHoursRemoveDate");
                remove.Clicked += (_, _) => model.RemoveException(day); body.Children.Add(remove);
            }
            var border = new Border { Padding = 12, Stroke = Color.FromArgb("#BACBC1"), StrokeShape = new RoundRectangle { CornerRadius = 8 }, Content = body };
            Content = border;
        }
        private static View Period(BusinessHoursDayEditor day)
        {
            var start = new TimePicker { Format = "HH:mm", FontSize = 14, AutomationId = "BusinessHoursStart" };
            start.SetBinding(TimePicker.TimeProperty, nameof(BusinessHoursPeriodEditor.Start));
            var end = new TimePicker { Format = "HH:mm", FontSize = 14, AutomationId = "BusinessHoursEnd" };
            end.SetBinding(TimePicker.TimeProperty, nameof(BusinessHoursPeriodEditor.End));
            var times = new Grid { ColumnDefinitions = [new(GridLength.Star), new(GridLength.Star)], ColumnSpacing = 12 };
            times.Add(Field("开始时间", start)); times.Add(Field("结束时间", end), 1);
            var note = Caption(""); note.SetBinding(Label.TextProperty, nameof(BusinessHoursPeriodEditor.NextDayNote));
            var remove = Button("删除时段", "BusinessHoursRemovePeriod");
            remove.Clicked += (_, _) => { if (remove.BindingContext is BusinessHoursPeriodEditor row) day.RemovePeriod(row); };
            return new VerticalStackLayout { Spacing = 4, Children = { times, note, remove } };
        }
        private static Page FindParentPage(Element element) => element is Page page ? page : element.Parent is { } parent ? FindParentPage(parent) : Shell.Current.CurrentPage;
    }
}
