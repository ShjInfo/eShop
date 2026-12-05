using System.Text.Json.Nodes;
using eShop.ClientApp.Services.Shops;
using eShop.StoreCommerce;

namespace eShop.ClientApp.Views;

public sealed class OrderAfterSalePage : ContentPage
{
    private readonly int shop;
    private readonly Guid order;
    private readonly OrderAfterSaleRole role;
    private readonly Func<CancellationToken, Task<OrderAfterSaleView>> read;
    private readonly Func<string, JsonObject, CancellationToken, Task> send;
    private readonly Func<string, CancellationToken, Task<byte[]>> photo;
    private readonly Func<Guid,CancellationToken,Task>? resumePayment;
    private readonly Func<Guid,Task>? openRelatedOrder;
    private readonly Func<Guid,Guid,CancellationToken,Task<TranscriptAsset>>? readTranscript;
    private readonly VerticalStackLayout panel = new() { Spacing = 12 };
    private readonly Label message = BusinessPageTypography.Body("", "after-sale-message");
    private readonly HashSet<Guid> viewedPhotos = [];
    private CancellationTokenSource scope = new();

    public OrderAfterSalePage(ShopRegistrationService shops, int shop, Guid order, OrderAfterSaleRole role)
        : this(shop,order,role,ct => shops.GetOrderAfterSaleAsync(shop,order,role,ct),
            (path, body, ct) => shops.SendServiceFulfillmentAsync(HttpMethod.Post,path,body,ct),
            async (path,ct) => (await shops.DownloadServiceFulfillmentAsync(path,ct)).Bytes)
    {
        readTranscript=(line,version,ct)=>shops.ReadTranscriptAssetAsync(shop,order,line,version,ct);
        openRelatedOrder=key=>Navigation.PushAsync(new OrderAfterSalePage(shops,shop,key,role));
        resumePayment=async (key,ct)=>
        {
            var payment=await shops.ResumeStorePaymentAsync(shop,key,ct);
            if(!Uri.TryCreate(payment.PayUrl,UriKind.Absolute,out var uri) || uri.Scheme is not ("https" or "http") ||
                !await Launcher.Default.OpenAsync(uri))
                throw new InvalidOperationException("本单收银台暂不可用，请刷新订单或在我的订单中继续付款。");
        };
    }

    internal OrderAfterSalePage(int shop, Guid order, OrderAfterSaleRole role,
        Func<CancellationToken,Task<OrderAfterSaleView>> read, Func<string,JsonObject,CancellationToken,Task> send,
        Func<string,CancellationToken,Task<byte[]>> photo)
    {
        this.shop=shop;
        this.order=order;
        this.role=role;
        this.read=read;
        this.send=send;
        this.photo=photo;
        Title="订单售后";
        BusinessPageTypography.ApplyPageTitle(this);
        Content=new ScrollView { Content=new VerticalStackLayout { Padding=16, Spacing=12, MaximumWidthRequest=680,
            Children={message,panel,ActionButton("刷新办理进度","after-sale-refresh",RefreshAsync)} } };
    }

    internal OrderAfterSaleView? Current { get; private set; }
    internal bool Busy { get; private set; }
    internal string? Failure { get; private set; }

    protected override async void OnAppearing()
    {
        base.OnAppearing();
        await RunAsync(RefreshAsync);
    }

    protected override void OnDisappearing()
    {
        scope.Cancel();
        scope.Dispose();
        scope=new();
        Current=null;
        panel.Children.Clear();
        viewedPhotos.Clear();
        message.Text="";
        base.OnDisappearing();
    }

    private async Task RefreshAsync(CancellationToken ct)
    {
        var view=await read(ct);
        ct.ThrowIfCancellationRequested();
        Current=view;
        panel.Children.Clear();
        var roleName=role switch { OrderAfterSaleRole.Merchant=>"商家",OrderAfterSaleRole.Reviewer=>"独立复核员",_=>"客户" };
        panel.Add(BusinessPageTypography.Body($"订单 {view.OrderNumber} · {roleName}"));
        panel.Add(BusinessPageTypography.Section(view.Status,"after-sale-status"));
        var paymentLabel=view.Category=="S26"?"月度基础费实付":"实付";
        panel.Add(BusinessPageTypography.Body($"{paymentLabel} ¥{view.Paid:F2} · 冻结金额 ¥{view.Frozen:F2}","after-sale-funds"));
        if(view.Inspection is { } inspection)
        {
            panel.Add(BusinessPageTypography.Body($"检测费实付 ¥{inspection.FeePaid:F2} · 维修及配件另付 ¥{inspection.AddOnPaid:F2}",
                "after-sale-inspection-payments"));
            panel.Add(BusinessPageTypography.Body(inspection.HasInspectionReport?"已提交检测报告":"缺少检测报告，检测费不可结算。",
                "after-sale-inspection-report"));
            panel.Add(BusinessPageTypography.Body(inspection.RepairStarted?"维修已登记开工":"维修未登记开工"));
        }
        if(view.Category=="S29")
        {
            panel.Add(BusinessPageTypography.Body($"洗护实付 ¥{view.Paid-view.LaundrySupplementPaid:F2} · 加项另付 ¥{view.LaundrySupplementPaid:F2}",
                "after-sale-laundry-payments"));
            if(view.CaseId.HasValue)
                panel.Add(BusinessPageTypography.Body($"洗护冻结 ¥{view.Frozen-view.LaundrySupplementFrozen:F2} · 加项冻结 ¥{view.LaundrySupplementFrozen:F2}",
                    "after-sale-laundry-holds"));
        }
        if(view.CleaningSupplementPaid>0m)
            panel.Add(BusinessPageTypography.Body($"基础清洗实付 ¥{view.Paid-view.CleaningSupplementPaid:F2} · 加项另付 ¥{view.CleaningSupplementPaid:F2}",
                "after-sale-cleaning-payments"));
        if (view.TranscriptSource is { } source)
        {
            panel.Add(BusinessPageTypography.Section("录音与计价"));
            panel.Add(BusinessPageTypography.Body($"成交时长 {source.Duration}","transcript-source-duration"));
            panel.Add(BusinessPageTypography.Body(
                $"原录音授权截止 {source.AccessUntil.ToOffset(TimeSpan.FromHours(8)):yyyy-MM-dd HH:mm:ss}（北京时间）"));
            panel.Add(BusinessPageTypography.Body(source.Status,"transcript-source-status"));
        }
        if (view.Maintenance is { } monthly) AddMaintenance(monthly);
        if (view.GardenTermination is { } termination) AddGardenTermination(termination);
        if (view.ExpiredGardenDispute)
            panel.Add(BusinessPageTypography.Body("套餐已到期，争议款仍冻结，等待独立复核。","after-sale-expired-hold"));
        if (view.DelegationReceiptStatus is { } receiptStatus)
            panel.Add(BusinessPageTypography.Body(receiptStatus,"after-sale-receipt-status"));
        if (view.ApprovedRefund is >0)
        {
            var status=view.RefundedAt.HasValue ? "已原路退回" : "待原路退款";
            var detail=view.RefundedAt.HasValue && view.RefundReceipts is not { Length: > 1 } ? $"\n退款凭据 {view.RefundKey:D}" : "";
            panel.Add(BusinessPageTypography.Body($"{status} ¥{view.ApprovedRefund:F2}{detail}","after-sale-refund"));
        }
        if (view.RefundReceipts is { Length: > 1 } receipts)
            foreach (var refund in receipts)
                panel.Add(BusinessPageTypography.Body($"{(view.Category=="S29"?(refund.IsSupplement?"加项付款 · ":"洗护付款 · "):"")}{(refund.AppliedAt.HasValue ? "已原路退回" : "待原路退款")} ¥{refund.Amount:F2}\n退款凭据 {refund.RefundKey:D}",
                    refund.IsSupplement?"after-sale-extra-refund":"after-sale-base-refund"));
        if (view.CaseId.HasValue) panel.Add(BusinessPageTypography.Body($"争议编号 {view.CaseId:D}\n争议原因 {view.Reason}"));
        if (view.Decision is not null) panel.Add(BusinessPageTypography.Body($"复核结论 {view.Decision}"));
        if (view.FoodHandoff is { } handoff)
        {
            panel.Add(BusinessPageTypography.Section(handoff.Heading));
            panel.Add(BusinessPageTypography.Body(handoff.PackagingRecord,"after-sale-packaging"));
            if (handoff.PiecesRecord is { } pieces) panel.Add(BusinessPageTypography.Body(pieces,"after-sale-pieces"));
            if (handoff.RefusalRecord is { } refusal) panel.Add(BusinessPageTypography.Body(refusal,"after-sale-refused"));
            if (handoff.RefusalKey.HasValue && role==OrderAfterSaleRole.Buyer)
                panel.Add(ActionButton(view.CaseId.HasValue?"确认拒收":"拒收并发起争议","after-sale-refuse",
                    ct=>ApplyAsync(OrderAfterSaleAction.Refuse,null,Guid.Empty,ct)));
            if (handoff.ShortPickupKey.HasValue && role==OrderAfterSaleRole.Buyer)
                panel.Add(ActionButton(handoff.ShortPickupLabel,"after-sale-short-pickup",
                    ct=>ApplyAsync(OrderAfterSaleAction.ConfirmShortPickup,null,Guid.Empty,ct)));
        }
        if (view.CanOpen)
        {
            var input=TextInput("争议原因","after-sale-reason");
            panel.Add(ActionButton("发起争议","after-sale-open",ct=>ApplyAsync(OrderAfterSaleAction.Open,input.Text,Guid.Empty,ct)));
        }
        if (view.CaseId.HasValue)
        {
            panel.Add(BusinessPageTypography.Section("双方凭据"));
            foreach (var evidence in view.Evidence)
            {
                var party=evidence.Party=="buyer"?"客户":"商家";
                var attachment=view.Photos.FirstOrDefault(item=>item.TransferKey==evidence.PhotoTransferKey);
                panel.Add(BusinessPageTypography.Body($"{party} · {evidence.Statement}{(attachment is null?"":$" · {attachment.Label}")}"));
                if (attachment is not null && role!=OrderAfterSaleRole.Reviewer) AddPhoto(attachment,$"after-sale-evidence-photo-{party}");
            }
            if (view.CanGiveEvidence && role!=OrderAfterSaleRole.Reviewer)
            {
                var input=TextInput("凭据说明","after-sale-evidence-text");
                var selection=new Picker { Title="关联本单交接照片", AutomationId="after-sale-evidence-photo", FontSize=14,
                    ItemsSource=new[] {"仅提交说明"}.Concat(view.Photos.Select(item=>item.Label)).ToArray(), SelectedIndex=0 };
                if (view.Photos.Length>0) panel.Add(selection);
                var request=Guid.NewGuid();
                input.TextChanged+=(_,_)=>request=Guid.NewGuid();
                selection.SelectedIndexChanged+=(_,_)=>request=Guid.NewGuid();
                panel.Add(ActionButton("提交凭据","after-sale-evidence",ct=>ApplyAsync(OrderAfterSaleAction.Evidence,input.Text,request,ct,
                    selection.SelectedIndex>0 ? view.Photos[selection.SelectedIndex-1].TransferKey : null)));
            }
        }
        if (role==OrderAfterSaleRole.Reviewer) AddReview(view);
        else if (view.Category is "G08" or "G09" or "G11" or "S19" or "S22" or "S24" or "S26" or "S29" or "S30" or "S31" or "S32")
        {
            panel.Add(BusinessPageTypography.Section(view.Category switch
            {
                "G08"=>"逐盘自取与成交分摊", "G09"=>"套餐各项自取与成交分摊", "G11"=>"逐件自取与成交分摊",
                "S19"=>"清洗计量与成交分摊", "S22"=>"分批转写与成交分摊",
                "S26"=>"巡检记录与基础费分摊", "S29"=>"逐件收衣、交还与成交分摊", "S30"=>"设计交付与成交分摊", "S31"=>"分批签收与成交分摊", "S32"=>"洗护交接与验收", _=>"四次养护与成交分摊"
            }));
            foreach (var line in view.Lines)
            {
                panel.Add(BusinessPageTypography.Body($"{line.Label} · ¥{line.Allocation:F2} · {line.DeliveryStatus}",
                    $"after-sale-visit-{line.Key:D}"));
                AddVisitDetails(line);
            }
        }
    }

    private void AddMaintenance(AfterSaleMaintenance item)
    {
        panel.Add(BusinessPageTypography.Section("服务月与续单"));
        panel.Add(BusinessPageTypography.Body($"服务期 {AfterSaleMaintenance.Time(item.PeriodStart)} 至 {AfterSaleMaintenance.Time(item.DueAt)}"));
        if (role==OrderAfterSaleRole.Buyer && item.PreviousOrderKey is { } previous && openRelatedOrder is not null)
            panel.Add(ActionButton("查看上月订单和退款","maintenance-prior",_=>openRelatedOrder(previous)));
        if (item.Renewal is { } renewal)
        {
            panel.Add(BusinessPageTypography.Body(renewal.Status,"maintenance-renewal-status"));
            panel.Add(BusinessPageTypography.Body($"下月基础费 ¥{renewal.Total:F2} · 约定 {renewal.ResponseHours} 小时内首次响应"));
            foreach(var visit in renewal.Visits) panel.Add(BusinessPageTypography.Body(visit.Record));
            if(role==OrderAfterSaleRole.Buyer)
            {
                if (renewal.OrderKey is { } next)
                {
                    if (openRelatedOrder is not null)
                        panel.Add(ActionButton("查看下月订单","maintenance-next",_=>openRelatedOrder(next)));
                    if (renewal.Paid==0 && resumePayment is not null)
                        panel.Add(ActionButton("前往续单收银台","maintenance-pay",ct=>resumePayment(next,ct)));
                }
                else
                {
                    var approved=renewal.ApprovedAt.HasValue;
                    var action=approved?OrderAfterSaleAction.CheckoutMaintenanceRenewal:OrderAfterSaleAction.ApproveMaintenanceRenewal;
                    var request=Guid.NewGuid();
                    panel.Add(ActionButton(approved?"创建待付款续单":"确认下月报价",approved?"maintenance-checkout":"maintenance-approve",
                        ct=>RunMaintenanceAsync(action,request,renewal.QuoteKey,ct,total:renewal.Total)));
                }
            }
        }
        else panel.Add(BusinessPageTypography.Body("暂无下月报价"));

        panel.Add(BusinessPageTypography.Section("故障报修"));
        panel.Add(BusinessPageTypography.Body($"约定 {item.ResponseHours} 小时内首次响应。客户报修提交成功后开始，商家首次给出处置指引或上门安排时停止。"));
        if(item.CanReport)
        {
            var equipment=new Entry { AutomationId="maintenance-equipment",Placeholder="设备名称或编号",MaxLength=200,FontSize=14 };
            panel.Add(equipment);
            var note=TextInput("故障说明","maintenance-description");
            note.MaxLength=600;
            var key=Guid.NewGuid();
            panel.Add(ActionButton("提交报修","maintenance-report",ct=>RunMaintenanceAsync(
                OrderAfterSaleAction.ReportMaintenanceFault,key,null,ct,note.Text,equipment.Text)));
        }

        foreach(var fault in item.Faults)
        {
            panel.Add(BusinessPageTypography.Section(fault.Equipment));
            panel.Add(BusinessPageTypography.Body($"{fault.Description} · 报修凭据 {fault.FaultKey:D}"));
            panel.Add(BusinessPageTypography.Body(fault.StatusLabel,$"maintenance-status-{fault.FaultKey:D}"));
            panel.Add(BusinessPageTypography.Body(fault.Timing));
            panel.Add(BusinessPageTypography.Body(fault.Elapsed,$"maintenance-elapsed-{fault.FaultKey:D}"));
            if(fault.ResponseRecord is { } record) panel.Add(BusinessPageTypography.Body(record));
            if(fault.OverdueRecord is { } overdue) panel.Add(BusinessPageTypography.Body(overdue,$"maintenance-overdue-{fault.FaultKey:D}"));
            if(!item.CanRespond || fault.RespondedAt.HasValue) continue;
            var kind=new Picker { Title="处理方式",ItemsSource=new[]{"远程处置","安排上门"},SelectedIndex=0,AutomationId=$"maintenance-kind-{fault.FaultKey:D}" };
            var visit=new Entry { Placeholder="北京时间 yyyy-MM-ddTHH:mm",AutomationId=$"maintenance-visit-{fault.FaultKey:D}",IsVisible=false };
            kind.SelectedIndexChanged+=(_,_)=>visit.IsVisible=kind.SelectedIndex==1;
            panel.Add(kind);
            panel.Add(visit);
            var response=TextInput("首次响应说明",$"maintenance-response-{fault.FaultKey:D}");
            response.MaxLength=600;
            panel.Add(ActionButton("提交首次响应",$"maintenance-respond-{fault.FaultKey:D}",ct=>
            {
                var dispatch=kind.SelectedIndex==1;
                var scheduled=dispatch ? OrderAfterSale.ParseMaintenanceVisit(visit.Text) ??
                    throw new InvalidOperationException("请填写北京时间的上门时段。") : (DateTimeOffset?)null;
                return RunMaintenanceAsync(OrderAfterSaleAction.RespondMaintenanceFault,Guid.NewGuid(),fault.FaultKey,ct,
                    response.Text,dispatch?"Dispatch":"RemoteGuidance",scheduled);
            }));
        }
    }

    private async Task RunMaintenanceAsync(OrderAfterSaleAction action,Guid request,Guid? target,CancellationToken ct,
        string? text=null,string? kind=null,DateTimeOffset? visit=null,decimal? total=null)
    {
        var command=OrderAfterSale.MaintenanceCommand(shop,order,role,action,request,target,text,kind,visit,total);
        await send(command.Path,command.Body,ct);
        await RefreshAsync(ct);
    }

    private void AddGardenTermination(AfterSaleGardenTermination item)
    {
        panel.Add(BusinessPageTypography.Section("协商提前解约"));
        AddText(item.StatusLabel,"garden-termination-status");
        if (item.AgreementKey is { } agreement) AddText($"解约凭据 {agreement:D}","garden-termination-agreement");
        if (item.Reason is { } reason) AddText($"解约说明 · {reason}");
        panel.Add(BusinessPageTypography.Section("保留已验收档期"));
        foreach (var slot in item.Retained) AddText(slot.Record,$"garden-retained-{slot.LineKey:D}");
        panel.Add(BusinessPageTypography.Section(item.Status=="Accepted"?"已释放档期":"拟取消档期"));
        foreach (var slot in item.Released) AddText(slot.Record,$"garden-released-{slot.LineKey:D}");
        AddText($"{(item.RefundedAt.HasValue?"已原路退回":"原付款应退")} ¥{item.RefundAmount:F2}","garden-termination-amount");
        if (item.RefundKey is { } refund) AddText($"退款凭据 {refund:D}","garden-termination-refund");
        if (item.CanPropose)
        {
            panel.Add(BusinessPageTypography.Body("解约说明"));
            var input=new Editor { AutomationId="garden-termination-reason",MaxLength=500,FontSize=14,AutoSize=EditorAutoSizeOption.TextChanges };
            panel.Add(input);
            var key=Guid.NewGuid();
            panel.Add(ActionButton("提出提前解约","garden-termination-propose",
                ct=>ApplyGardenTerminationAsync(OrderAfterSaleAction.ProposeGardenTermination,key,input.Text,item.RefundAmount,ct)));
        }
        if (item.CanDecide && item.AgreementKey is { } pending)
        {
            AddText("确认后释放上列待取消档期，并按原付款退回对应金额。");
            panel.Add(ActionButton("确认提前解约","garden-termination-accept",
                ct=>ApplyGardenTerminationAsync(OrderAfterSaleAction.AcceptGardenTermination,pending,null,item.RefundAmount,ct)));
            panel.Add(ActionButton("拒绝解约","garden-termination-decline",
                ct=>ApplyGardenTerminationAsync(OrderAfterSaleAction.DeclineGardenTermination,pending,null,item.RefundAmount,ct)));
        }

        void AddText(string value,string? id=null)
        {
            var label=BusinessPageTypography.Body(value);
            if (id is not null) label.AutomationId=id;
            panel.Add(label);
        }
    }

    private async Task ApplyGardenTerminationAsync(OrderAfterSaleAction action,Guid key,string? reason,decimal amount,CancellationToken ct)
    {
        var command=OrderAfterSale.Command(shop,order,role,action,reason,key,expectedRefund:amount);
        await send(command.Path,command.Body,ct);
        await RefreshAsync(ct);
    }

    private void AddReview(OrderAfterSaleView view)
    {
        panel.Add(BusinessPageTypography.Section("复核交接与成交明细"));
        if (view.ReviewNotBefore is { } opens)
            panel.Add(BusinessPageTypography.Body($"未履约款仍冻结，可于 {opens.ToOffset(TimeSpan.FromHours(8)):yyyy-MM-dd HH:mm}（北京时间）后裁定。"));
        foreach (var attachment in view.Photos) AddPhoto(attachment,$"after-sale-photo-{attachment.TransferKey:D}");
        var selected=new Dictionary<Guid,CheckBox>();
        foreach (var line in view.Lines)
        {
            var check=new CheckBox { IsChecked=line.Accepted, IsEnabled=view.CanResolve && line.CanRetain && !line.MustRetain };
            if (line.CanRetain) selected[line.Key]=check;
            var label=BusinessPageTypography.Body($"{line.Label} · ¥{line.Allocation:F2} · {(line.Accepted||line.IsPickup?line.DeliveryStatus:line.CanRetain?"待核对":"无可结算凭据")}");
            var row=new HorizontalStackLayout { Spacing=8, Children={check,label} };
            panel.Add(row);
            AddVisitDetails(line);
        }
        if (view.CanResolve)
        {
            var attestation=new CheckBox { AutomationId="after-sale-photo-attestation" };
            if (view.RequiresPhotoReview)
                panel.Add(new HorizontalStackLayout { Children={attestation,BusinessPageTypography.Body(view.PhotoReviewPrompt)} });
            var reason=TextInput("裁定说明","after-sale-decision-text");
            panel.Add(ActionButton("提交裁定","after-sale-resolve",ct=>
            {
                if (view.RequiresPhotoReview && (!attestation.IsChecked || !view.Photos.All(item=>viewedPhotos.Contains(item.TransferKey))))
                    throw new InvalidOperationException("请打开本单照片并确认已核对相关凭据。");
                return ApplyAsync(OrderAfterSaleAction.Resolve,reason.Text,Guid.Empty,ct,
                    retain:selected.Where(item=>item.Value.IsChecked).Select(item=>item.Key).ToArray(),
                    checkedPhotos:attestation.IsChecked ? viewedPhotos.ToArray() : []);
            }));
        }
        if (view.CanClose)
            panel.Add(ActionButton("确认到账并结案","after-sale-close",ct=>ApplyAsync(OrderAfterSaleAction.Close,null,Guid.Empty,ct,refund:view.RefundKey)));
    }

    private void AddVisitDetails(AfterSaleLine line)
    {
        if (line.MeasurementRecord is { } measurement)
            panel.Add(BusinessPageTypography.Body(measurement,$"after-sale-measurement-{line.Key:D}"));
        if (line.AppointmentRecord is { } appointment) panel.Add(BusinessPageTypography.Body(appointment));
        if (line.LaundryHandoff is { } intake)
            panel.Add(BusinessPageTypography.Body(intake.Record,$"after-sale-laundry-handoff-{line.Key:D}"));
        if (line.AcceptanceRecord is { } confirmation)
            panel.Add(BusinessPageTypography.Body(confirmation,$"after-sale-acceptance-{line.Key:D}"));
        if (Current?.Category=="S22" && role==OrderAfterSaleRole.Buyer && line.Accepted &&
            line.ProofKey is { } version && readTranscript is { } readDelivery)
            panel.Add(ActionButton("查看已验收转写稿",$"transcript-delivery-{line.Key:D}",async ct=>
            {
                var asset=await readDelivery(line.Key,version,ct);
                if(asset.Format!="text/plain") throw new InvalidOperationException("本单暂无法显示书面转写稿。");
                var document=new ContentPage
                {
                    Title="已验收转写稿",
                    Content=new ScrollView { Padding=16,Content=BusinessPageTypography.Body(asset.Text,"transcript-delivery-text") }
                };
                await Navigation.PushAsync(document);
            }));
    }

    private void AddPhoto(AfterSalePhoto attachment,string automation)
    {
        var image=new Image { IsVisible=false,HeightRequest=170,Aspect=Aspect.AspectFit,AutomationId=automation+"-preview" };
        panel.Add(ActionButton(attachment.Label,automation,async ct=>
        {
            var bytes=await photo(OrderAfterSale.PhotoPath(shop,order,attachment.TransferKey,role,attachment.LineKey),ct);
            ct.ThrowIfCancellationRequested();
            image.Source=ImageSource.FromStream(()=>new MemoryStream(bytes,writable:false));
            image.IsVisible=true;
            viewedPhotos.Add(attachment.TransferKey);
        }));
        panel.Add(image);
    }

    private Editor TextInput(string placeholder,string id)
    {
        panel.Add(BusinessPageTypography.Body(placeholder));
        var result=new Editor { Placeholder=placeholder,AutomationId=id,MaxLength=2000,FontSize=14,AutoSize=EditorAutoSizeOption.TextChanges };
        panel.Add(result);
        return result;
    }

    private async Task ApplyAsync(OrderAfterSaleAction action,string? text,Guid request,CancellationToken ct,
        Guid? attachment=null,Guid[]? retain=null,Guid[]? checkedPhotos=null,Guid? refund=null)
    {
        var handoff=Current?.FoodHandoff;
        var key=action==OrderAfterSaleAction.ConfirmShortPickup?handoff?.ShortPickupKey:handoff?.RefusalKey;
        var command=OrderAfterSale.Command(shop,order,role,action,text,request,attachment,retain,checkedPhotos,refund,Current?.Category,
            key,handoff?.OfferedPieces);
        await send(command.Path,command.Body,ct);
        await RefreshAsync(ct);
    }

    private Button ActionButton(string title,string id,Func<CancellationToken,Task> action)
    {
        var button=new Button { Text=title,AutomationId=id,FontSize=14,MinimumHeightRequest=42 };
        button.SetAppThemeColor(Button.BackgroundColorProperty,Color.FromArgb("#15563C"),Color.FromArgb("#91D3AB"));
        button.SetAppThemeColor(Button.TextColorProperty,Colors.White,Color.FromArgb("#133725"));
        button.Clicked+=async(_,_)=>await RunAsync(action);
        return button;
    }

    private async Task RunAsync(Func<CancellationToken,Task> action)
    {
        if (Busy) return;
        Busy=true;
        Failure=null;
        message.Text="";
        var ct=scope.Token;
        try { await action(ct); }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { }
        catch (Exception error)
        {
            if (!ct.IsCancellationRequested) message.Text=Failure=error.Message;
        }
        finally { Busy=false; }
    }
}
