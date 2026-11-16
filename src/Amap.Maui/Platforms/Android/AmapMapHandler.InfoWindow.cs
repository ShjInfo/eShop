#nullable enable
using Android.Graphics;
using Android.Graphics.Drawables;
using Android.Views;
using Android.Widget;
using AmapCore = Com.Amap.Api.Maps.AMap;
using NativeMarker = Com.Amap.Api.Maps.Model.Marker;
using View = Android.Views.View;
using Color = Android.Graphics.Color;

namespace EShop.Maui.Amap;

public sealed partial class AmapMapHandler
{
    private const int InfoWindowWidthDp = 270;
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
        }
    }

    private void PanToFitInfoWindow(NativeMarker marker)
    {
        if (_shownMarker is null || _map is not { } map || marker.Position is not { } position ||
            map.Projection?.ToScreenLocation(position) is not { } screen) return;

        var density = Context.Resources?.DisplayMetrics?.Density ?? 1;
        var edge = (InfoWindowWidthDp / 2 + 8) * density;
        if (screen.X < edge || screen.X > PlatformView.Width - edge || screen.Y < 160 * density)
            map.MoveCamera(Com.Amap.Api.Maps.CameraUpdateFactory.NewLatLng(position));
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
            _phone!.Visibility = details?.HasPhone == true ? ViewStates.Visible : ViewStates.Gone;
            _wechat!.Visibility = details?.HasWechat == true ? ViewStates.Visible : ViewStates.Gone;
            _navigate!.Enabled = details?.CanNavigate == true;
            _navigate.ContentDescription = _navigate.Enabled ? "导航" : "暂无坐标";
            if (_coverUrl == details?.CoverUrl) return;

            _coverRequest?.Cancel();
            _coverUrl = details?.CoverUrl;
            _cover!.SetImageDrawable(null);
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
            var body = new LinearLayout(context) { Orientation = Orientation.Vertical };
            body.SetPadding(Dp(10), Dp(8), Dp(10), Dp(6));
            var background = new GradientDrawable();
            background.SetColor(Color.White);
            background.SetCornerRadius(Dp(10));
            body.Background = background;
            root.AddView(body, new LinearLayout.LayoutParams(Dp(InfoWindowWidthDp), -2));

            var heading = new LinearLayout(context);
            heading.SetGravity(GravityFlags.CenterVertical);
            body.AddView(heading);
            var cover = _cover = new ImageView(context);
            cover.SetScaleType(ImageView.ScaleType.CenterCrop);
            cover.SetBackgroundColor(Color.Rgb(235, 241, 238));
            heading.AddView(cover, new LinearLayout.LayoutParams(Dp(56), Dp(48)) { RightMargin = Dp(8) });
            var text = new LinearLayout(context) { Orientation = Orientation.Vertical };
            heading.AddView(text, new LinearLayout.LayoutParams(0, -2, 1));
            var name = _name = new TextView(context) { TextSize = 16 };
            name.SetTextColor(Color.Rgb(20, 33, 26));
            name.SetTypeface(null, TypefaceStyle.Bold);
            name.SetMaxLines(2);
            text.AddView(name);
            var summary = _summary = new TextView(context) { TextSize = 12 };
            summary.SetTextColor(Color.Rgb(59, 72, 64));
            text.AddView(summary);

            var contact = new LinearLayout(context);
            contact.SetGravity(GravityFlags.End);
            body.AddView(contact);
            _phone = AddContact("电话", "phone");
            _wechat = AddContact("微信", "wechat");
            _navigate = AddContact("导航", "nav");

            var actions = new LinearLayout(context);
            actions.SetGravity(GravityFlags.End);
            body.AddView(actions);
            AddAction("主营产品", true);
            AddAction("关闭", false);
            root.AddView(new BubblePointer(context), new LinearLayout.LayoutParams(Dp(24), Dp(10)));
            return root;

            Android.Widget.Button AddContact(string title, string kind)
            {
                var button = new Android.Widget.Button(context) { Text = title, TextSize = 12 };
                button.Click += (_, _) => (handler.VirtualView as NativeMap)?.NotifyInfoWindowContact(kind);
                contact.AddView(button);
                return button;
            }

            void AddAction(string title, bool openProducts)
            {
                var action = new Android.Widget.Button(context) { Text = title, TextSize = 12 };
                action.Click += (_, _) => (handler.VirtualView as NativeMap)?.NotifyInfoWindowAction(openProducts);
                actions.AddView(action);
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
                if (bitmap is not null && !request.IsCancellationRequested) target.SetImageBitmap(bitmap);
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
