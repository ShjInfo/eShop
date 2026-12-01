#nullable enable
using Android.Graphics;
using Android.Graphics.Drawables;
using Android.Views;
using Android.Widget;
using AmapCore = Com.Amap.Api.Maps.AMap;
using Color = Android.Graphics.Color;
using NativeMarker = Com.Amap.Api.Maps.Model.Marker;
using View = Android.Views.View;

namespace EShop.Maui.Amap;

public sealed partial class AmapMapHandler
{
    private const int InfoWindowWidthDp = 240;
    private DateTimeOffset _infoWindowCameraUntil;
    private ShopInfoWindowAdapter? _infoWindow;
    private NativeMarker? _shownMarker;

    private void UpdateInfoWindow()
    {

        _shownMarker?.HideInfoWindow();
        _shownMarker = null;
        if (VirtualView is NativeMap { InfoWindowPin: { } pin } &&
            _pinToMarker.TryGetValue(pin, out var marker))
        {
            _shownMarker = marker;
            _infoWindow?.Render((VirtualView as NativeMap)?.InfoWindowDetails);
            marker.ShowInfoWindow();
            PanToFitInfoWindow(marker);
        }
    }

    private void PanToFitInfoWindow(NativeMarker marker)
    {
        if (_shownMarker is null || _map is not { } map || marker.Position is not { } position ||
            map.Projection?.ToScreenLocation(position) is not { } screen) return;

        var density = Context.Resources?.DisplayMetrics?.Density ?? 1;
        var inset=(VirtualView as NativeMap)?.InfoWindowDetails?.BottomInsetDp??0;
        var available=Math.Max(0,PlatformView.Height-inset*density);
        var cardHeight=160*density;
        var targetY=Math.Max(cardHeight+8*density,(available-cardHeight)/2+cardHeight+6*density);
        var dx=screen.X-PlatformView.Width/2f;
        var dy=screen.Y-targetY;
        if(Math.Abs(dx)>1||Math.Abs(dy)>1)
        {
            _infoWindowCameraUntil=DateTimeOffset.UtcNow.AddSeconds(1);
            map.MoveCamera(Com.Amap.Api.Maps.CameraUpdateFactory.ScrollBy((float)dx,(float)dy));
        }
    }

    private sealed class ShopInfoWindowAdapter(AmapMapHandler handler) : Java.Lang.Object, AmapCore.IInfoWindowAdapter
    {
        private static readonly HttpClient Images = new() { Timeout = TimeSpan.FromSeconds(5) };

        private LinearLayout? _root;
        private ImageView? _cover;
        private TextView? _name;
        private TextView? _summary;
        private Android.Widget.Button? _phone;
        private Android.Widget.Button? _wechat;
        private Android.Widget.Button? _navigate;
        private string? _coverUrl;
        private CancellationTokenSource? _coverRequest;

        public View? GetInfoContents(NativeMarker? marker) => null;

        // AMap probes the adapter with a placeholder marker before the first selection.
        public View GetInfoWindow(NativeMarker? marker) => _root ??= CreateView();

        public void Render(MapPinDetails? details)
        {
            _root ??= CreateView();
            _name!.Text = details?.Name;
            _summary!.Text = details?.Summary;
            _phone!.Enabled = details?.HasPhone == true;
            _wechat!.Enabled = details?.HasWechat == true;
            _phone.Alpha = _phone.Enabled ? 1 : .35f;
            _wechat.Alpha = _wechat.Enabled ? 1 : .35f;
            _navigate!.Enabled = details?.CanNavigate == true;
            _navigate.ContentDescription = _navigate.Enabled ? "导航" : "暂无坐标";
            if (_coverUrl == details?.CoverUrl) return;

            _coverRequest?.Cancel();
            _coverUrl = details?.CoverUrl;
            _cover!.SetImageDrawable(null);
            _name.Visibility=ViewStates.Visible;
            _summary.Visibility=ViewStates.Visible;
            if (Uri.TryCreate(_coverUrl, UriKind.Absolute, out var image) && image.Scheme is "http" or "https")
            {
                var cts = new CancellationTokenSource();
                _coverRequest = cts;
                _ = LoadCoverAsync(image, _cover, cts);
            }
        }

        private LinearLayout CreateView()
        {
            var context = handler.Context;
            int Dp(int value) => (int)Math.Round(value * (context.Resources?.DisplayMetrics?.Density ?? 1));
            var root = new LinearLayout(context) { Orientation = Orientation.Vertical };
            root.SetGravity(GravityFlags.CenterHorizontal);
            root.SetBackgroundColor(Color.Transparent);
            var body = new FrameLayout(context) { ClipToOutline=true };
            var background = new GradientDrawable();
            background.SetColor(Color.White);
            background.SetCornerRadius(Dp(10));
            body.Background = background;
            root.AddView(body, new LinearLayout.LayoutParams(Dp(InfoWindowWidthDp), Dp(150)));
            var cover = _cover = new ImageView(context);
            cover.SetScaleType(ImageView.ScaleType.CenterCrop);
            cover.SetBackgroundColor(Color.Rgb(235, 241, 238));
            cover.ContentDescription="店铺 Logo";
            body.AddView(cover,new FrameLayout.LayoutParams(-1,-1));
            var text = new LinearLayout(context) { Orientation = Orientation.Vertical };
            text.SetPadding(Dp(12),Dp(14),Dp(36),0);
            body.AddView(text,new FrameLayout.LayoutParams(-1,-2,GravityFlags.Top));
            var name = _name = new TextView(context) { TextSize = 16 };
            name.SetTextColor(Color.Rgb(20, 33, 26));
            name.SetTypeface(null, TypefaceStyle.Bold);
            name.SetMaxLines(2);
            text.AddView(name);
            var summary = _summary = new TextView(context) { TextSize = 12 };
            summary.SetTextColor(Color.Rgb(59, 72, 64));
            text.AddView(summary);

            var overlay=new LinearLayout(context){Orientation=Orientation.Vertical};
            overlay.SetBackgroundColor(Color.Argb(218,255,255,255));
            body.AddView(overlay,new FrameLayout.LayoutParams(-1,Dp(68),GravityFlags.Bottom));
            var contact = new LinearLayout(context);
            overlay.AddView(contact,new LinearLayout.LayoutParams(-1,Dp(36)));
            _wechat = AddContact("微信", "wechat");
            _phone = AddContact("电话", "phone");
            AddContact("站内私信", "message");
            var divider=new View(context);divider.SetBackgroundColor(Color.Argb(45,52,81,62));
            overlay.AddView(divider,new LinearLayout.LayoutParams(-1,Dp(1)));
            var navigation=new LinearLayout(context);navigation.SetGravity(GravityFlags.CenterVertical);
            navigation.SetPadding(Dp(10),0,Dp(4),0);
            overlay.AddView(navigation,new LinearLayout.LayoutParams(-1,Dp(31)));
            var caption=new TextView(context){Text="导航到店",TextSize=11};caption.SetTextColor(Color.Rgb(52,81,62));
            navigation.AddView(caption,new LinearLayout.LayoutParams(0,-2,1));
            _navigate=new Android.Widget.Button(context){Text="导航 ↗",TextSize=11};StyleButton(_navigate);
            _navigate.Click+=(_,_)=> (handler.VirtualView as NativeMap)?.NotifyInfoWindowContact("nav");
            navigation.AddView(_navigate,new LinearLayout.LayoutParams(Dp(76),-1));
            var close=new Android.Widget.Button(context){Text="×",TextSize=20,ContentDescription="关闭店铺名片"};StyleButton(close);
            close.SetBackgroundColor(Color.Argb(215,255,255,255));
            close.Click+=(_,_)=> (handler.VirtualView as NativeMap)?.NotifyInfoWindowAction(false);
            body.AddView(close,new FrameLayout.LayoutParams(Dp(32),Dp(32),GravityFlags.Top|GravityFlags.Right));
            root.AddView(new BubblePointer(context), new LinearLayout.LayoutParams(Dp(24), Dp(10)));
            return root;

            Android.Widget.Button AddContact(string title, string kind)
            {
                var button = new Android.Widget.Button(context) { Text = title, TextSize = 12 };
                StyleButton(button);button.ContentDescription=title;
                button.Click += (_, _) => (handler.VirtualView as NativeMap)?.NotifyInfoWindowContact(kind);
                contact.AddView(button,new LinearLayout.LayoutParams(0,-1,1));
                return button;
            }

            void StyleButton(Android.Widget.Button button)
            {
                button.SetMinWidth(0);button.SetMinimumWidth(0);button.SetMinHeight(0);button.SetMinimumHeight(0);
                button.SetPadding(Dp(3),0,Dp(3),0);button.SetAllCaps(false);
                button.SetBackgroundColor(Color.Transparent);button.SetTextColor(Color.Rgb(36,72,52));
            }
        }

        private async Task LoadCoverAsync(Uri image, ImageView target, CancellationTokenSource request)
        {
            try
            {
                using var response = await Images.GetAsync(image, HttpCompletionOption.ResponseHeadersRead, request.Token);
                if (!response.IsSuccessStatusCode || response.Content.Headers.ContentLength > 2_000_000) return;
                await using var stream = await response.Content.ReadAsStreamAsync(request.Token);
                using var buffer = new MemoryStream();
                var chunk = new byte[8192];
                int count;
                while ((count = await stream.ReadAsync(chunk, request.Token)) != 0)
                {
                    if (buffer.Length + count > 2_000_000) return;
                    buffer.Write(chunk, 0, count);
                }
                var bytes = buffer.ToArray();
                var bitmap = BitmapFactory.DecodeByteArray(bytes, 0, bytes.Length);
                if (bitmap is not null && !request.IsCancellationRequested)
                {
                    target.SetImageBitmap(bitmap);
                    _name!.Visibility=ViewStates.Gone;
                    _summary!.Visibility=ViewStates.Gone;
                }
            }
            catch (Exception ex) when (ex is HttpRequestException or IOException or OperationCanceledException or Java.Lang.IllegalStateException)
            {
                System.Diagnostics.Debug.WriteLine($"Shop cover unavailable: {ex.GetType().Name}");
            }
            finally
            {
                if (ReferenceEquals(_coverRequest, request)) _coverRequest = null;
                request.Dispose();
            }
        }
    }

    private sealed class BubblePointer(Android.Content.Context context) : View(context)
    {
        protected override void OnDraw(Canvas canvas)
        {
            base.OnDraw(canvas);
            using var paint = new Android.Graphics.Paint(PaintFlags.AntiAlias) { Color = Color.White };
            using var path = new Android.Graphics.Path();
            path.MoveTo(0, 0);
            path.LineTo(Width / 2f, Height);
            path.LineTo(Width, 0);
            path.Close();
            canvas.DrawPath(path, paint);
        }
    }
}
