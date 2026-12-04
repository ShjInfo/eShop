using eShop.ClientApp.Services.Shops;
using eShop.StoreCommerce;

namespace eShop.ClientApp.Views;

public sealed class BoardingPickupPage : ContentPage
{
    private readonly Func<Guid, Guid, bool, CancellationToken, Task<ServiceBoardingPickup>> request;
    private readonly Func<Guid, Guid, CancellationToken, Task<byte[]>> readPhoto;
    private readonly Entry code = new() { Placeholder = "粘贴客户发给您的签收编号", AutomationId = "boarding-code" };
    private readonly Label status = BusinessPageTypography.Body("");
    private readonly Label checklist = BusinessPageTypography.Body("");
    private readonly Image photo = new() { HeightRequest = 240, Aspect = Aspect.AspectFit, AutomationId = "boarding-photo" };
    private readonly Button confirm = new() { Text = "确认已按清单接回", AutomationId = "boarding-confirm", IsVisible = false };
    private CancellationTokenSource scope = new();
    private Window? visibleWindow;
    private bool busy;
    private int version;
    private Guid order;
    private Guid transfer;

    public BoardingPickupPage(ShopRegistrationService shops, int shop)
        : this((order, transfer, confirm, ct) => shops.GetBoardingPickupAsync(shop, order, transfer, confirm, ct),
            async (order, transfer, ct) =>
                (await shops.DownloadServiceFulfillmentAsync(ServiceFulfillment.BoardingPhotoPath(shop, order, transfer, pickup: true), ct)).Bytes)
    {
    }

    internal BoardingPickupPage(Func<Guid, Guid, bool, CancellationToken, Task<ServiceBoardingPickup>> request,
        Func<Guid, Guid, CancellationToken, Task<byte[]>> readPhoto)
    {
        this.request = request;
        this.readPhoto = readPhoto;
        Title = "寄养代接签收";
        var lookup = new Button { Text = "核对归还清单", AutomationId = "boarding-lookup" };
        lookup.Clicked += async (_, _) => await RunAsync(false);
        confirm.Clicked += async (_, _) => await RunAsync(true);
        code.TextChanged += (_, _) => Clear();
        photo.IsVisible = false;
        Content = new ScrollView
        {
            Content = new VerticalStackLayout { Padding = 16, Spacing = 12, MaximumWidthRequest = 680,
                Children = { BusinessPageTypography.Section("核对本单归还"), code, lookup, status, checklist, photo, confirm } }
        };
    }

    internal ServiceBoardingPickup? Receipt { get; private set; }
    internal bool Busy => busy;
    internal string Status => status.Text;

    protected override void OnAppearing()
    {
        base.OnAppearing();
        visibleWindow = Window;
        if (visibleWindow is not null) visibleWindow.Deactivated += OnDeactivated;
    }

    protected override void OnDisappearing()
    {
        if (visibleWindow is not null) visibleWindow.Deactivated -= OnDeactivated;
        visibleWindow = null;
        Clear();
        scope.Cancel();
        scope.Dispose();
        scope = new();
        base.OnDisappearing();
    }

    private async Task RunAsync(bool signing)
    {
        if (busy || signing && Receipt is null) return;
        busy = true;
        Clear();
        status.Text = "";
        var current = version;
        var ct = scope.Token;
        try
        {
            if (!signing)
            {
                var parts = (code.Text ?? "").Trim().Split('/');
                if (parts.Length != 2 || !Guid.TryParse(parts[0], out order) || !Guid.TryParse(parts[1], out transfer))
                {
                    status.Text = "请核对客户提供的签收编号。";
                    return;
                }
            }
            var elapsed = System.Diagnostics.Stopwatch.StartNew();
            var receipt = await request(order, transfer, signing, ct);
            var bytes = receipt.HasPhoto ? await readPhoto(order, transfer, ct) : null;
            if (current != version || ct.IsCancellationRequested) return;
            var remaining = receipt.AvailableMilliseconds - elapsed.ElapsedMilliseconds;
            if (remaining <= 0)
            {
                status.Text = "代接授权已失效。";
                return;
            }
            Receipt = receipt;
            status.Text = receipt.ConfirmedAt.HasValue ? "归还已签收。" : "请核对归还清单及照片。";
            checklist.Text = $"宠物编号 {receipt.PetKey:D}\n{receipt.Condition}\n归还凭据 {receipt.EvidenceKey:D}\n授权截止 {receipt.AuthorizedUntil.ToOffset(TimeSpan.FromHours(8)):yyyy-MM-dd HH:mm}（北京时间）";
            if (bytes is not null)
            {
                photo.Source = ImageSource.FromStream(() => new MemoryStream(bytes, writable: false));
                photo.IsVisible = true;
            }
            confirm.IsVisible = !receipt.ConfirmedAt.HasValue;
            _ = EndDisplayAsync(current, remaining, ct);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { }
        catch (Exception error)
        {
            if (current == version && !ct.IsCancellationRequested)
                status.Text = error is ShopOperationsRequestException or HttpRequestException
                    ? "当前无法查看或签收，请核对本单授权后重试。" : error.Message;
        }
        finally { busy = false; }
    }

    private async Task EndDisplayAsync(int current, long remaining, CancellationToken ct)
    {
        try { await Task.Delay(TimeSpan.FromMilliseconds(remaining), ct); }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { return; }
        if (current != version) return;
        Clear();
        status.Text = "清单已收起，请重新核对授权。";
    }

    private void OnDeactivated(object? sender, EventArgs e) => Clear();

    private void Clear()
    {
        version++;
        Receipt = null;
        checklist.Text = "";
        confirm.IsVisible = false;
        photo.IsVisible = false;
        photo.Source = null;
    }
}
