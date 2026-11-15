using System.Globalization;

namespace eShop.ClientApp.Views;

public sealed class ShopLocationPickerView : ContentPage
{
    private readonly TaskCompletionSource<(double Latitude, double Longitude)?> _selection = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private bool _closing;
    public Task<(double Latitude, double Longitude)?> Selection => _selection.Task;

    public ShopLocationPickerView(string url,bool canEdit=true,string selectionHint=null)
    {
        if(!canEdit)url+=(url.Contains('?')?"&":"?")+"readonly=1";
        Title = canEdit?"选择店铺位置":"查看店铺位置";
        var cancel = new Button { Text = canEdit?"取消选点":"关闭地图" };
        cancel.Clicked += async (_, _) =>
        {
            if(_closing)return;_closing=true;
            try{await Navigation.PopModalAsync();_selection.TrySetResult(null);}
            catch(Exception ex){_selection.TrySetException(ex);}
        };
        var hint = new Label { Text = canEdit?(selectionHint??"地图需要联网；选点后点击“确认选点”，返回表单继续填写或保存。"):"地图需要联网；当前申请已审核，仅查看位置。", Margin = 12 };
        var web = new WebView { Source = url, UserAgent = "eShop-ShopLocation/1.0" };
        web.Navigating += async (_, e) =>
        {
            if (!Uri.TryCreate(e.Url, UriKind.Absolute,out var uri)) { e.Cancel = true; return; }
            if (uri.Scheme == "eshop-location")
            {
                e.Cancel = true;
                if(!canEdit)return;
                var values = System.Web.HttpUtility.ParseQueryString(uri.Query);
                if (uri.Host != "select" || !double.TryParse(values["lat"],NumberStyles.Float,CultureInfo.InvariantCulture,out var lat)
                    || !double.TryParse(values["lng"],NumberStyles.Float,CultureInfo.InvariantCulture,out var lng)
                    || !double.IsFinite(lat) || !double.IsFinite(lng) || Math.Abs(lat)>90 || Math.Abs(lng)>180) return;
                if(_closing)return;_closing=true;
                try{await Navigation.PopModalAsync();_selection.TrySetResult((lat,lng));}
                catch(Exception ex){_selection.TrySetException(ex);}
            }
            else if (!e.Url.StartsWith(url.Split('?')[0],StringComparison.Ordinal))
            {
                e.Cancel = true;
                if (uri.Scheme is "https" or "http") await Launcher.Default.OpenAsync(uri);
            }
        };
        web.Navigated += (_,e) => { if(e.Result != WebNavigationResult.Success) hint.Text = "地图加载失败，请检查网络，取消后重新选点。"; };
        var grid = new Grid { RowDefinitions = [new RowDefinition(GridLength.Auto),new RowDefinition(GridLength.Auto),new RowDefinition(GridLength.Star)] };
        grid.Add(cancel); grid.Add(hint,0,1); grid.Add(web,0,2); Content = grid;
    }
    protected override void OnDisappearing() { if(!_closing)_selection.TrySetResult(null); base.OnDisappearing(); }
}
