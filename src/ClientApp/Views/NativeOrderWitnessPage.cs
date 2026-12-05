using eShop.Chat;
using eShop.ClientApp.Services.Identity;
using eShop.ClientApp.Services.Shops;

namespace eShop.ClientApp.Views;

internal sealed class NativeOrderWitnessPage : ContentPage
{
    private readonly ShopRegistrationService service;
    private readonly CustomerContext customers;
    private readonly CustomerContext.Scope account;
    private readonly Func<CancellationToken,Task<OrderWitnessContext>> read;
    private readonly Func<OrderWitnessScope,OrderWitnessReference,Task> portal;
    private readonly int shop;
    private readonly Guid order;
    private readonly string purpose;
    private readonly Label status = new() { FontSize=13 };
    private readonly Label terms = new() { FontSize=14,LineBreakMode=LineBreakMode.WordWrap };
    private readonly Picker excerpts = new() { Title="选择双方已确认的私聊片段",AutomationId="order-witness-excerpt" };
    private readonly Button conversation,agreement,attach;
    private CancellationTokenSource lifetime;
    private OrderWitnessContext current;
    private bool busy;

    internal NativeOrderWitnessPage(ShopRegistrationService service,CustomerContext customers,int shop,Guid order,string purpose,
        Func<CancellationToken,Task<OrderWitnessContext>> read,Func<OrderWitnessScope,OrderWitnessReference,Task> portal)
    {
        this.service=service;
        this.customers=customers;
        account=customers.Current.Scope;
        this.shop=shop;
        this.order=order;
        this.purpose=purpose;
        this.read=read;
        this.portal=portal;
        Title="订单见证";
        conversation=Action("打开本单原生私聊","order-witness-private",OpenChatAsync);
        agreement=Action("核对本单补充协议","order-witness-contract",OpenContractAsync);
        attach=Action("带入见证并继续办理","order-witness-apply",ContinueAsync);
        excerpts.ItemDisplayBinding=new Binding(nameof(ChatExcerptCase.ConfirmedOnUtc),stringFormat:"{0:g}");
        excerpts.SelectedIndexChanged+=(_,_)=>UpdateActions();
        Content=new ScrollView {Content=new VerticalStackLayout {Padding=16,Spacing=10,Children={
            new Label {Text="本单见证",FontSize=16},status,terms,conversation,excerpts,agreement,attach,
            Action("刷新见证记录","order-witness-refresh",RefreshAsync),
            Action("打开订单业务页","order-witness-portal",()=>portal(null,null)),
            Action("返回订单","order-witness-close",()=>Navigation.PopAsync())
        }}};
        UpdateActions();
    }

    protected override void OnAppearing()
    {
        base.OnAppearing();
        lifetime=new();
        customers.Changed+=AccountChanged;
        _=RunAsync(RefreshAsync);
    }

    protected override void OnDisappearing()
    {
        customers.Changed-=AccountChanged;
        lifetime?.Cancel();
        lifetime?.Dispose();
        lifetime=null;
        base.OnDisappearing();
    }

    private void AccountChanged()
    {
        if(!customers.IsCurrent(account))MainThread.BeginInvokeOnMainThread(()=>
        {
            lifetime?.Cancel();
            ClearOrder();
            status.Text="账号已切换，请重新打开订单。";
        });
    }

    private CancellationToken Token()
    {
        if(!customers.IsCurrent(account)||!account.IsAuthenticated||lifetime is null||lifetime.IsCancellationRequested)
            throw new OperationCanceledException();
        return lifetime.Token;
    }

    private void ClearOrder()
    {
        current=null;
        terms.Text="";
        excerpts.ItemsSource=null;
        UpdateActions();
    }

    private void UpdateActions()
    {
        conversation.IsEnabled=!busy&&current is not null;
        excerpts.IsEnabled=conversation.IsEnabled;
        agreement.IsEnabled=attach.IsEnabled=conversation.IsEnabled&&excerpts.SelectedItem is ChatExcerptCase;
    }

    private Button Action(string text,string id,Func<Task> action)
    {
        var button=new Button {Text=text,AutomationId=id,FontSize=14,MinimumHeightRequest=44};
        button.Clicked+=async (_,_)=>await RunAsync(action);
        return button;
    }

    private async Task RunAsync(Func<Task> action)
    {
        if(busy)return;
        busy=true;
        UpdateActions();
        try { Token(); await action(); }
        catch(OperationCanceledException) { }
        catch(Exception error) when(error is HttpRequestException or InvalidOperationException or IOException or System.Text.Json.JsonException)
        { if(lifetime is {IsCancellationRequested:false})status.Text=error.Message; }
        finally { busy=false;UpdateActions(); }
    }

    private async Task RefreshAsync()
    {
        var selected=(excerpts.SelectedItem as ChatExcerptCase)?.Id;
        ClearOrder();
        status.Text="正在核对本单与对方账号…";
        var context=await read(Token());
        Token();
        if(!context.Order.IsValid()||context.Order.OrderId!=order||context.Order.ShopId!=shop||context.Order.Purpose!=purpose||
            context.Contact is not {State:"Accepted"}||context.Contact.Id==Guid.Empty)
            throw new InvalidOperationException("返回的见证范围和本单不一致。");
        var rows=(await service.OrderWitnessExcerptsAsync(context,Token())).Where(row=>row.Order==context.Order&&row.State=="Witnessed").ToArray();
        Token();
        current=context;
        excerpts.ItemsSource=rows;
        excerpts.SelectedItem=rows.FirstOrDefault(row=>row.Id==selected)??(rows.Length==1?rows[0]:null);
        terms.Text=$"{context.Contact.Name}\n{context.Terms}";
        status.Text=rows.Length==0?"请在原已配对的设备打开本单私聊，双方核对并确认所选片段。":"请选择已确认的本单片段，核对补充协议。";
    }

    private Task OpenChatAsync() => Navigation.PushModalAsync(new PrivateContactPage(service,customers,account,current.Contact,current.Order));

    private WitnessFile AgreementFor(ChatExcerptCase excerpt)=>OrderWitnessDocument.Create(current.Order,excerpt.Id,excerpt.Digest,current.Terms);

    private Task OpenContractAsync() => excerpts.SelectedItem is ChatExcerptCase excerpt
        ? Navigation.PushModalAsync(new ContractWitnessPage(service,customers,account,current.Contact,current.Order,AgreementFor(excerpt)))
        : Task.CompletedTask;

    private async Task ContinueAsync()
    {
        if(excerpts.SelectedItem is not ChatExcerptCase excerpt)return;
        var digest=WitnessDocument.Digest([AgreementFor(excerpt)]);
        var cases=await service.WitnessCasesAsync(current.Contact.Id,Token());
        Token();
        var match=cases.FirstOrDefault(row=>row.Order==current.Order&&row.Digest==digest&&row.State=="Witnessed")
            ??throw new InvalidOperationException("本单补充协议仍需双方确认。");
        var proof=await service.ReadOrderWitnessProofAsync(current.Contact.Id,new(current.Order,excerpt.Id,match.Id),Token());
        Token();
        if(proof.Order!=current.Order||proof.ExcerptId!=excerpt.Id||proof.ContractId!=match.Id||proof.ContractDigest!=digest)
            throw new InvalidOperationException("见证凭据与本单版本不一致。");
        await portal(current.Order,new(proof.ContactId,proof.ExcerptId,match.Id));
    }
}
