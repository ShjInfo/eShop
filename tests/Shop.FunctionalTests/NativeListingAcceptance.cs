#if ESHOP_LISTING_ACCEPTANCE
using System.Security.Cryptography;
using eShop.ClientApp.Services.Identity;
using eShop.ClientApp.Services.Settings;
using eShop.ClientApp.Services.Shops;
using eShop.StoreCommerce;

namespace eShop.ClientApp.Views.Development;

internal static class NativeListingAcceptance
{
    private static string ConfigPath => Path.Combine(FileSystem.AppDataDirectory, "listing-fixture.txt");
    internal static bool Enabled =>
#if ANDROID
        File.Exists(ConfigPath);
#else
        Environment.GetEnvironmentVariable("ESHOP_LISTING_NATIVE_CONFIG") is not null;
#endif

    internal static Window Create()
    {
#if ANDROID
        var configuration = File.ReadAllLines(ConfigPath);
        var evidence = Path.Combine(FileSystem.AppDataDirectory, "listing-evidence");
#else
        var configuration = File.ReadAllLines(Environment.GetEnvironmentVariable("ESHOP_LISTING_NATIVE_CONFIG"));
        var evidence = Environment.GetEnvironmentVariable("ESHOP_LISTING_NATIVE_OUTPUT");
#endif
        var endpoint = new Uri(configuration[0]);
        if (endpoint.Scheme != "http" || endpoint.Host != "127.0.0.1" || endpoint.Port < 1024)
            throw new InvalidOperationException("The acceptance build only connects to the private loopback fixture.");
        var client = new HttpClient(new FixtureTransport(endpoint, configuration[1])) { Timeout = TimeSpan.FromSeconds(20) };
        var mock = new IdentityMockService();
        mock.SignInAsync().GetAwaiter().GetResult();
        var service = new ShopRegistrationService(client, new SettingsService(), mock);
        var editor = new ShopListingTemplatesPage(1, service);
        var navigation = new NavigationPage(editor);
        var window = new Window(navigation) { Title = "街商汇 · 隔离商品模板验收" };
#if WINDOWS
        window.Width = 980;
        window.Height = 900;
#endif
        var started = false;
        editor.Loaded += async (_, _) =>
        {
            if (started) return;
            started = true;
            Directory.CreateDirectory(evidence);
            try { await RunAsync(navigation, editor, service, configuration.Skip(2), evidence); }
            catch (Exception e) { await File.WriteAllTextAsync(Path.Combine(evidence, "error.txt"), e.ToString()); }
        };
        return window;
    }

    private static async Task RunAsync(NavigationPage navigation, ShopListingTemplatesPage editor,
        ShopRegistrationService service, IEnumerable<string> drafts, string evidence)
    {
        const string kind = "draft";
        await WaitAsync(() => editor.AcceptanceReady, "店铺模板未加载");
        foreach (var row in drafts)
        {
            var fields = row.Split('|');
            var (code, id) = (fields[0], fields[1]);
            var key = Guid.Parse(id);
            await editor.OpenAcceptanceDraftAsync(key);
            var gallery = await service.GetListingGalleryAsync(1, kind, id, default);
            var initial = gallery.Images.Single(image => image.IsPrimary).ImageKey;
            if (fields.Length is 4 or 5)
            {
                var draft = await service.GetListingDraftAsync(1, key, default);
                var expectedVersion = int.Parse(fields[2], System.Globalization.CultureInfo.InvariantCulture);
                if (draft.TemplateVersion != expectedVersion || draft.Template?.Version != expectedVersion || initial != Guid.Parse(fields[3]))
                    throw new InvalidOperationException($"{code} 历史模板版本或已保存主图不一致");
                await CheckScreensAsync(initial, "");
                if (fields.Length == 5)
                {
                    var agreementField = Elements(editor).OfType<Label>().FirstOrDefault(label => label.Text == fields[4]);
                    if (draft.Template?.Agreement is null || agreementField is null)
                        throw new InvalidOperationException($"{code} 服务约定字段未按固定版本呈现");
                    var scroll = Elements(editor).OfType<ScrollView>().First();
                    await scroll.ScrollToAsync(agreementField, ScrollToPosition.Center, false);
                    await SaveScreenAsync(Path.Combine(evidence, code, "04-agreement.png"));
                }
                await File.AppendAllTextAsync(Path.Combine(evidence, "receipts.tsv"),
                    $"{code}\t{id}\t{expectedVersion}\t{initial:D}\t{gallery.Revision}\t{fields.ElementAtOrDefault(4)}\n");
                continue;
            }
            var target = gallery.Images.Single(image => !image.IsPrimary).ImageKey;
            var important = code is "G08" or "S25";
            if (important) await CheckScreensAsync(initial, "before-");

            var galleryButton = FindButton(editor, "编辑草稿图集");
            ((IButton)galleryButton).Clicked();
            await WaitAsync(() => navigation.CurrentPage != editor && FindButton(navigation.CurrentPage, "设为主图") is not null, $"{code}图集未加载");
            ((IButton)FindButton(navigation.CurrentPage, "设为主图")).Clicked();
            await WaitAsync(() => FindLabel(navigation.CurrentPage, "图集已保存。"), $"{code}主图未保存");
            var updated = await service.GetListingGalleryAsync(1, kind, id, default);
            if (updated.Images.Single(image => image.IsPrimary).ImageKey != target || updated.Revision <= gallery.Revision)
                throw new InvalidOperationException($"{code} did not persist the manually selected cover");
            await navigation.PopAsync();
            await CheckScreensAsync(target, "");
            await File.AppendAllTextAsync(Path.Combine(evidence, "receipts.tsv"), $"{code}\t{id}\t{initial:D}\t{target:D}\t{updated.Revision}\n");

            async Task CheckScreensAsync(Guid imageKey, string prefix)
            {
                var expected = SHA256.HashData(await service.GetListingImageAsync(1, kind, id, imageKey, false, default));
                var folder = Path.Combine(evidence, code);
                Directory.CreateDirectory(folder);
                await WaitAsync(() => editor.AcceptanceReady && FindImage(editor) is not null, $"{code}上架编辑未显示主图");
                await CheckImageAsync(editor, expected, code, "editor");
                await SaveScreenAsync(Path.Combine(folder, prefix + "01-editor.png"));
                ((IButton)FindButton(editor, "预览方卡和详情")).Clicked();
                await WaitAsync(() => navigation.CurrentPage != editor && FindImage(navigation.CurrentPage) is not null, $"{code}方卡未显示主图");
                var preview = navigation.CurrentPage;
                await CheckImageAsync(preview, expected, code, "card");
                await SaveScreenAsync(Path.Combine(folder, prefix + "02-square-card.png"));
                ((IButton)FindButton(preview, code.StartsWith('I') ? "信息详情" : "商品详情")).Clicked();
                await WaitAsync(() => FindImage(preview) is not null && FindButton(preview, "商汇方卡") is not null, $"{code}详情未显示主图");
                await CheckImageAsync(preview, expected, code, "detail");
                await SaveScreenAsync(Path.Combine(folder, prefix + "03-detail.png"));
                await navigation.PopAsync();
                await WaitAsync(() => editor.AcceptanceReady, $"{code}返回编辑未完成");
            }
        }
        await File.WriteAllTextAsync(Path.Combine(evidence, "done.txt"), "PASS");
    }

    private static async Task CheckImageAsync(Page page, byte[] expected, string code, string view)
    {
        var image = FindImage(page);
        if (image.Source is not StreamImageSource source)
            throw new InvalidOperationException($"{code} {view} has no stored primary image");
        await using var stream = await source.Stream(default);
        if (!(await SHA256.HashDataAsync(stream)).SequenceEqual(expected))
            throw new InvalidOperationException($"{code} {view} displayed a different primary image");
    }

    private static async Task SaveScreenAsync(string file)
    {
        await Task.Delay(180);
        var capture = await Screenshot.Default.CaptureAsync();
        await using var input = await capture.OpenReadAsync(ScreenshotFormat.Png);
        await using var output = File.Create(file);
        await input.CopyToAsync(output);
    }

    private static async Task WaitAsync(Func<bool> ready, string failure)
    {
        for (var attempt = 0; attempt < 240; attempt++)
        {
            if (ready()) return;
            await Task.Delay(75);
        }
        throw new InvalidOperationException(failure);
    }

    private static Button FindButton(Page page, string text) => Elements(page).OfType<Button>().FirstOrDefault(button=>button.Text==text);
    private static bool FindLabel(Page page, string text) => Elements(page).OfType<Label>().Any(label=>label.Text==text);
    private static Image FindImage(Page page) => Elements(page).OfType<Image>().FirstOrDefault(image=>image.AutomationId=="listing-draft-primary");
    private static IEnumerable<IVisualTreeElement> Elements(IVisualTreeElement root)
    {
        yield return root;
        foreach (var child in root.GetVisualChildren())
        foreach (var element in Elements(child))
            yield return element;
    }

    private sealed class FixtureTransport(Uri endpoint, string token) : DelegatingHandler(new SocketsHttpHandler { UseProxy = false, AllowAutoRedirect = false })
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            var path = request.RequestUri.PathAndQuery;
            if (!path.StartsWith("/platform-admin-api/api/hosted-shops/1/api/listing-templates", StringComparison.Ordinal))
                throw new InvalidOperationException("The acceptance transport only allows the fixture listing endpoints.");
            request.RequestUri = new Uri(endpoint, path);
            request.Headers.Authorization = new("Bearer", token);
            return base.SendAsync(request, ct);
        }
    }
}
#endif
