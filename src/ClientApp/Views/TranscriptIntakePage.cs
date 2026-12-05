using eShop.ClientApp.Services.Shops;
using eShop.StoreCommerce;

namespace eShop.ClientApp.Views;

internal sealed class TranscriptIntakePage : ContentPage
{
    private readonly int shop;
    private readonly Guid draft;
    private readonly ShopRegistrationService service;
    private readonly VerticalStackLayout panel=new(){Spacing=12};
    private readonly Label notice=BusinessPageTypography.Body("","transcript-notice");
    private readonly Guid requestKey=Guid.NewGuid();
    private readonly Guid orderKey=Guid.NewGuid();
    private Guid? request;
    private byte[]? audio;
    private StoreOrder? checkedOut;
    private CancellationTokenSource lifetime=new();

    internal Func<CancellationToken,Task<(string Name,byte[] Bytes)?>>? FixtureFilePicker { get; set; }
    internal Func<Uri,Task<bool>>? FixtureCashier { get; set; }
    internal TranscriptIntakeState? Current { get; private set; }
    internal bool Busy { get; private set; }
    internal string? Failure { get; private set; }

    internal TranscriptIntakePage(ShopRegistrationService service,int shop,Guid draft)
    {
        this.service=service;
        this.shop=shop;
        this.draft=draft;
        Title="录音转写";
        BusinessPageTypography.ApplyPageTitle(this);
        Content=new ScrollView { Content=new VerticalStackLayout { Padding=16,Spacing=12,MaximumWidthRequest=650,Children={notice,panel} } };
    }

    protected override async void OnAppearing()
    {
        base.OnAppearing();
        await RunAsync(RefreshAsync);
    }

    protected override void OnDisappearing()
    {
        lifetime.Cancel();
        lifetime.Dispose();
        lifetime=new();
        audio=null;
        base.OnDisappearing();
    }

    private async Task RefreshAsync(CancellationToken ct)
    {
        if(request is { } key)
        {
            Current=await service.ReadTranscriptRequestAsync(shop,draft,key,ct);
            ct.ThrowIfCancellationRequested();
            RenderRequest(Current);
            return;
        }
        var plan=await service.ReadTranscriptPlanAsync(shop,draft,ct);
        ct.ThrowIfCancellationRequested();
        panel.Children.Clear();
        panel.Add(BusinessPageTypography.Section(plan.Title));
        panel.Add(BusinessPageTypography.Body($"¥{plan.MinuteRate:F2}／分钟 · 分 {plan.Batches} 批交付"));
        panel.Add(BusinessPageTypography.Body(TranscriptIntake.FormatHint));
        var selected=BusinessPageTypography.Body("尚未选择录音","transcript-file");
        panel.Add(Button("选择 WAV 文件","transcript-pick",async token=>
        {
            audio=null;
            selected.Text="尚未选择录音";
            var file=FixtureFilePicker is { } picker ? await picker(token) : await PickAsync(token);
            if(file is not { } chosen) return;
            if(!Path.GetExtension(chosen.Name).Equals(".wav",StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException(TranscriptIntake.FormatHint);
            audio=chosen.Bytes;
            selected.Text=chosen.Name;
        }));
        panel.Add(selected);
        panel.Add(BusinessPageTypography.Body("转写要求"));
        var scope=new Editor { AutomationId="transcript-scope",MaxLength=500,FontSize=14,AutoSize=EditorAutoSizeOption.TextChanges };
        panel.Add(scope);
        var expiry=new Picker { ItemsSource=new[]{"24 小时","3 天","7 天"},SelectedIndex=0,Title="授权有效期",AutomationId="transcript-hours" };
        panel.Add(expiry);
        var consent=new CheckBox { AutomationId="transcript-consent",VerticalOptions=LayoutOptions.Start };
        var disclosure=new Grid { ColumnDefinitions={new(GridLength.Auto),new(GridLength.Star)} };
        disclosure.Add(consent);
        disclosure.Add(BusinessPageTypography.Body(TranscriptIntake.ConsentLabel),1);
        panel.Add(disclosure);
        panel.Add(Button("上传录音并授权","transcript-upload",async token=>
        {
            if(!consent.IsChecked) throw new InvalidOperationException("请先确认原录音授权。");
            if(audio is not { } selectedBytes) throw new InvalidOperationException("请先选择 WAV 文件。");
            var hours=expiry.SelectedIndex switch { 1=>72,2=>168,_=>24 };
            var result=await service.UploadTranscriptAsync(shop,draft,new(requestKey,scope.Text??"",hours,true,
                Convert.ToBase64String(selectedBytes)),token);
            audio=null;
            request=result.RequestKey;
            await RefreshAsync(token);
        }));
    }

    private void RenderRequest(TranscriptIntakeState state)
    {
        panel.Children.Clear();
        panel.Add(BusinessPageTypography.Section("本单报价"));
        panel.Add(BusinessPageTypography.Body($"录音时长 {state.AudioSeconds} 秒","transcript-duration"));
        panel.Add(BusinessPageTypography.Body($"授权截止 {state.AccessUntil.ToOffset(TimeSpan.FromHours(8)):yyyy-MM-dd HH:mm}（北京时间）"));
        panel.Add(BusinessPageTypography.Body($"需求编号 {state.RequestKey:D}","transcript-request"));
        if(state.OrderKey is { } existing)
        {
            panel.Add(BusinessPageTypography.Body($"订单 {existing:D}","transcript-order"));
            panel.Add(Button("查看订单售后","transcript-after-sale",_=>Navigation.PushAsync(
                new OrderAfterSalePage(service,shop,existing,OrderAfterSaleRole.Buyer))));
            panel.Add(Button("打开本单收银台","transcript-cashier",async ct=>
            {
                var order=checkedOut is { RequestId:var key, PayUrl:not null } && key==existing
                    ? checkedOut : await service.ResumeStorePaymentAsync(shop,existing,ct);
                if(!Uri.TryCreate(order.PayUrl,UriKind.Absolute,out var uri) || !(uri.Scheme=="https" || uri.Scheme=="http" && uri.IsLoopback) || !string.IsNullOrEmpty(uri.UserInfo) ||
                    !await (FixtureCashier?.Invoke(uri)??Launcher.Default.OpenAsync(uri)))
                    throw new InvalidOperationException("本单当前没有可用的在线收银台，请到我的订单刷新。");
            }));
        }
        else if(state.Expired) panel.Add(BusinessPageTypography.Body("录音授权已到期。请重新提交需求。"));
        else if(state.QuoteKey is { } quote && state.Total is { } total)
        {
            foreach(var batch in state.Batches)
                panel.Add(BusinessPageTypography.Body($"{batch.Terms} · {batch.Seconds} 秒 · ¥{batch.Amount:F2}"));
            panel.Add(BusinessPageTypography.Body($"应付 ¥{total:F2}","transcript-total"));
            if(state.Approved) panel.Add(BusinessPageTypography.Body("报价已确认，创建订单后另行付款。"));
            panel.Add(Button(state.Approved?"创建待付款订单":"确认本单报价",state.Approved?"transcript-checkout":"transcript-approve",async ct=>
            {
                if(state.Approved) checkedOut=await service.CheckoutTranscriptAsync(shop,quote,orderKey,total,ct);
                else await service.ApproveTranscriptAsync(shop,quote,total,ct);
                await RefreshAsync(ct);
            }));
        }
        else panel.Add(BusinessPageTypography.Body("录音已授权，等待本店转写人员出具分批报价。"));
        panel.Add(Button("刷新报价和订单","transcript-refresh",RefreshAsync));
    }

    private static async Task<(string Name,byte[] Bytes)?> PickAsync(CancellationToken ct)
    {
        var file=await FilePicker.Default.PickAsync(new PickOptions { PickerTitle="选择需要转写的 WAV 文件" });
        if(file is null) return null;
        if(!Path.GetExtension(file.FileName).Equals(".wav",StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException(TranscriptIntake.FormatHint);
        await using var stream=await file.OpenReadAsync();
        return (file.FileName,await TranscriptIntake.ReadAudioAsync(stream,ct));
    }

    private Button Button(string text,string id,Func<CancellationToken,Task> action)
    {
        var button=new Button { Text=text,AutomationId=id,FontSize=14,MinimumHeightRequest=42 };
        button.Clicked+=async (_,_)=>await RunAsync(action);
        return button;
    }

    private async Task RunAsync(Func<CancellationToken,Task> work)
    {
        if(Busy) return;
        Busy=true;
        notice.Text=Failure=null;
        var ct=lifetime.Token;
        try { await work(ct); }
        catch(OperationCanceledException) when(ct.IsCancellationRequested) { }
        catch(Exception error) { if(!ct.IsCancellationRequested) notice.Text=Failure=error.Message; }
        finally { Busy=false; }
    }
}
