using eShop.ClientApp.ViewModels;

namespace eShop.ClientApp.Views;

public sealed class ShopLocationView : ContentPageBase, IQueryAttributable
{
    private readonly ShopLocationViewModel _model;
    private bool _wrapped, _picking;
    protected override bool RefreshCurrencyOnAppearing => false;
    public ShopLocationView(ShopLocationViewModel model)
    {
        _model = model; BindingContext = model; Title = "店铺位置";
        var status = BusinessPageTypography.Body(""); status.SetBinding(Label.TextProperty, nameof(model.Message));
        var address = new Editor { MaxLength = 500, AutoSize = EditorAutoSizeOption.TextChanges, FontSize = 14, Placeholder = "填写客户可识别的店铺地址", AutomationId = "ShopLocationAddress" };
        address.SetBinding(Editor.TextProperty, nameof(model.Location));
        var coordinates = BusinessPageTypography.Body(""); coordinates.SetBinding(Label.TextProperty, nameof(model.Coordinates));
        var pick = new Button { Text = "在地图上选择店铺位置", FontSize = 14, AutomationId = "ShopLocationPick" };
        pick.Clicked += async (_, _) =>
        {
            if (!model.CanEdit || _picking) return;
            var version = model.SelectionVersion;
            _picking = true;
            try
            {
                var picker = new ShopLocationPickerView(model.MapUrl);
                await Navigation.PushModalAsync(picker);
                if (await picker.Selection is { } point && model.CanAcceptSelection(version)) model.SelectPoint(point.Latitude, point.Longitude);
            }
            catch (Exception error) { await DisplayAlertAsync("店铺位置", error.Message, "知道了"); }
            finally { _picking = false; }
        };
        var save = new Button { Text = "保存店铺位置", FontSize = 14, AutomationId = "ShopLocationSave" };
        save.SetBinding(Button.CommandProperty, nameof(model.SaveCommand)); save.SetBinding(IsEnabledProperty, nameof(model.CanSave));
        var editor = new VerticalStackLayout { Spacing = 12, Children = { BusinessPageTypography.Section("店铺地址"), address,
            BusinessPageTypography.Section("地图位置"), coordinates, pick, BusinessPageTypography.Body("选点后保存。店铺地址与地图位置会用于网页端和客户端的街图展示。"), save } };
        editor.SetBinding(IsVisibleProperty, nameof(model.Ready)); editor.SetBinding(IsEnabledProperty, nameof(model.CanEdit));
        var reload = new Button { Text = "重新加载", FontSize = 14 };
        reload.Clicked += async (_, _) =>
        {
            if (model.IsWorking) return;
            if (model.IsDirty && !await DisplayAlertAsync("位置尚未保存", "是否放弃当前修改并重新读取？", "重新加载", "继续编辑")) return;
            await model.ReloadAsync();
        };
        Content = new ScrollView { Content = new VerticalStackLayout { Padding = 16, Spacing = 12, MaximumWidthRequest = 900, Children = { status, reload, editor } } };
        TaskPageNavigation.Attach(this, "返回经营", "//Main/ShopOperations", mayLeave: async () =>
            !model.IsWorking && (!model.IsDirty || await DisplayAlertAsync("位置尚未保存", "是否离开并放弃本次修改？", "离开", "继续编辑")));
        model.PropertyChanged += (_, args) => { if (args.PropertyName == nameof(model.CurrentShop) && Content is AdminNavigationHost host) host.RefreshShopHeader(); };
    }
    public void ApplyQueryAttributes(IDictionary<string, object> query)
    {
        _model.ApplyQueryAttributes(query);
        if (!_wrapped) { AdminNavigationHost.WrapChild(this, "shop-location"); _wrapped = true; }
    }
    protected override void OnDisappearing() { if (!_picking) _model.Stop(); base.OnDisappearing(); }
}
