#if DEBUG && (WINDOWS || ANDROID)
using eShop.ClientApp.Models.User;
using eShop.ClientApp.Services.AppEnvironment;
using eShop.ClientApp.Services.Identity;
using eShop.ClientApp.Services.PersonalLedger;
using eShop.ClientApp.Services.Pos;
using eShop.ClientApp.Services.Settings;
using eShop.ClientApp.Services.Shops;
using Microsoft.Extensions.DependencyInjection;
using SkiaSharp;

namespace eShop.ClientApp.Views.Development;

internal static class PersonalLedgerPreview
{
    internal static bool Enabled =>
#if ANDROID && ESHOP_PERSONAL_LEDGER_PREVIEW
        true;
#else
        AppContext.TryGetSwitch("eShop.PersonalLedgerPreview", out var value) && value;
#endif
    internal static Page Create()
    {
        if (AuthInputStylePreview.Enabled) return AuthInputStylePreview.Create();
        var navigation = new NavigationPage(new Host()) { BarBackgroundColor = Colors.White, BarTextColor = Colors.Black, BackgroundColor = Colors.White };
#if ANDROID
        navigation.Behaviors.Add(new CommunityToolkit.Maui.Behaviors.StatusBarBehavior
        { StatusBarColor = Colors.White, StatusBarStyle = CommunityToolkit.Maui.Core.StatusBarStyle.DarkContent });
#endif
        return navigation;
    }
    private sealed class Host : ContentPage
    {
        private bool _opened;
        internal Host()
        {
            Title = "小账本布局样例";
            var open = new Button { Text = "打开小账本样例", Margin = 24 };
            open.Clicked += async (_, _) => { _opened = false; await OpenAsync(); };
            Content = open;
            Loaded += async (_, _) => await OpenAsync();
        }
        private async Task OpenAsync()
        {
            if (_opened || Handler?.MauiContext is null) return; _opened = true;
            try
            {
                var services = Handler.MauiContext.Services;
                var customers = new CustomerContext();
                customers.TrySetIdentity(customers.Current.Scope, new UserInfo { UserId = "ledger-layout-preview-" + Guid.NewGuid().ToString("N"),
                    PreferredUsername = "ledger-preview", Name = "布局样例", Roles = ["Registered"] });
                var dataDirectory = Path.Combine(
#if ANDROID
                    FileSystem.CacheDirectory,
#else
                    AppContext.BaseDirectory,
#endif
                    "LedgerPreviewData");
                var store = new LedgerStore(Path.Combine(dataDirectory, "personal-ledger"));
                var photos = new LedgerPhotoStore(Path.Combine(dataDirectory, "personal-ledger-photos"));
                using var bitmap = new SKBitmap(900, 1300);
                using (var canvas = new SKCanvas(bitmap))
                {
                    canvas.Clear(SKColors.White);
                    using var paint = new SKPaint { Color = SKColors.Black, IsAntialias = true };
                    using var font = new SKFont(SKTypeface.Default, 38);
                    canvas.DrawText("RECEIPT - LAYOUT SAMPLE", 45, 90, SKTextAlign.Left, font, paint);
                    canvas.DrawText("2026-11-24  08:00", 45, 160, SKTextAlign.Left, font, paint);
                    canvas.DrawText("Breakfast    CNY 38.50", 45, 270, SKTextAlign.Left, font, paint);
                    canvas.DrawLine(45, 330, 850, 330, paint);
                    canvas.DrawText("Total        CNY 38.50", 45, 430, SKTextAlign.Left, font, paint);
                }
                using var image = SKImage.FromBitmap(bitmap); using var encoded = image.Encode(SKEncodedImageFormat.Jpeg, 90);
                var attachment = await photos.AddAsync(LedgerSyncService.Owner(customers.Current.Scope), new MemoryStream(encoded.ToArray()), "receipt-sample.jpg");
                await store.AddAsync(LedgerSyncService.Owner(customers.Current.Scope),
                [
                    new LedgerEntry { Id = "preview-breakfast", Amount = 38.5m, Category = "餐饮", Counterparty = "社区早餐店", Note = "两人早餐", OccurredAt = DateTime.Today.AddHours(8), Attachments = [attachment] },
                    new LedgerEntry { Amount = 126.8m, Category = "日用购物", Counterparty = "社区生活超市", Note = "粮油和清洁用品", Source = "平台消费", OccurredAt = DateTime.Today.AddDays(-1).AddHours(17) },
                    new LedgerEntry { Amount = 5000, Direction = "收入", Category = "工资", Counterparty = "工资收入", OccurredAt = DateTime.Today.AddDays(-3).AddHours(10) },
                    new LedgerEntry { Amount = 12, Direction = "退款", RefundOf = "preview-breakfast", Category = "餐饮", Counterparty = "社区早餐店", Note = "样例部分退款", OccurredAt = DateTime.Today.AddHours(12) }
                ]);
                await store.AddAsync(LedgerSyncService.Owner(customers.Current.Scope), Enumerable.Range(1, 91).Select(i => new LedgerEntry
                {
                    Id = "preview-pagination-" + i, Amount = 5 + i % 23 * 3.6m,
                    Category = new[] { "餐饮", "交通", "日用购物", "学习", "通信", "娱乐" }[i % 6],
                    Direction = i % 13 == 0 ? "收入" : "支出", Currency = i % 17 == 0 ? "USD" : "CNY",
                    Counterparty = "布局样例商户 " + i, Note = "分页与图表测试数据",
                    OccurredAt = new DateTime(DateTime.Today.Year, DateTime.Today.Month, 1).AddDays((i - 1) % DateTime.DaysInMonth(DateTime.Today.Year, DateTime.Today.Month)).AddHours(9 + i % 10)
                }));
                var sync = new LedgerSyncService(customers, services.GetRequiredService<IAppEnvironmentService>(), services.GetRequiredService<ISettingsService>(), dataDirectory: dataDirectory);
                string privacyValue = null;
                var privacy = new LedgerPrivacy(() => Task.FromResult(privacyValue), value => { privacyValue = value; return Task.CompletedTask; });
#if WINDOWS
                await privacy.ConfigureAsync("", "layout-preview-2026"); privacy.Lock();
#endif
                await Navigation.PushAsync(new PersonalLedgerPage(customers, services.GetRequiredService<IPosMemberCheckoutService>(), sync, services.GetRequiredService<ShopRegistrationService>(), store, photos,
                    new LedgerCategoryStore(Path.Combine(dataDirectory, "categories")), privacy));
            }
            catch (Exception error) { Content = new Label { Text = error.ToString(), Margin = 20 }; }
        }
    }
}
#endif
