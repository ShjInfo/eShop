using System.Globalization;
using eShop.Shop.API;

namespace eShop.ClientApp.Views;

public sealed partial class ShopInventoryOpeningView
{
    private ShopOpeningDraft _draft;
    private int _step;
    private bool _dirty, _wizardAck;
    private bool _dateConfirmed;
    private Button _wizardApply;
    private readonly Dictionary<long,(Entry Quantity,Entry Cost,CheckBox Confirmed)> _inputs = new();
    private DatePicker _date = new() { AutomationId="OpeningDate", MaximumDate=DateTime.Today };

    private void ResetWizard(){_draft=null;_step=0;_dirty=false;_wizardAck=false;_dateConfirmed=false;_inputs.Clear();}
    private async Task LoadWizardAsync(CancellationToken ct)
    {
        _openingScan=null;_showOpeningScan=true;
        _openingScan=await Get<ShopOpeningScan>("/inventory/opening/scan",ct);
        _draft=await Get<ShopOpeningDraft>("/inventory/opening/draft",ct);
        if(_draft.Revision==0)_draft=_draft with {OpeningDate=_openingScan.OpeningDate};
        ct.ThrowIfCancellationRequested();
        _date.Date=_draft.OpeningDate.ToDateTime(TimeOnly.MinValue);
        _warehouse.Text=WarehouseDisplay(_draft.WarehouseCode);
        _dateConfirmed=_draft.SavedAtUtc.HasValue;
        RenderWizard();
    }
    private void RenderWizard()
    {
        // Persist values in the draft, not in native controls whose handlers may be disposed on navigation.
        // Release the old wrappers, then create fresh date/warehouse controls for each render.
        if(_date.Parent is Layout dateParent)dateParent.Children.Remove(_date);
        if(_warehouse.Parent is Layout warehouseParent)warehouseParent.Children.Remove(_warehouse);
        Editor.Children.Clear();Rows.Children.Clear();Detail.Children.Clear();_inputs.Clear();
        _date=new DatePicker {AutomationId="OpeningDate",MaximumDate=DateTime.Today,Date=_draft.OpeningDate.ToDateTime(TimeOnly.MinValue)};
        _warehouse=new Entry {AutomationId="OpeningWarehouse",MaxLength=30,Text=WarehouseDisplay(_draft.WarehouseCode)};
        var welcome=Text("先核对，再安心开店");welcome.FontSize=19;
        welcome.SetAppThemeColor(Label.TextColorProperty,Color.FromArgb("#1E3A3A"),Color.FromArgb("#E2E8F0"));
        welcome.Margin=new Thickness(0,2,0,4);Editor.Children.Add(welcome);
        Editor.Children.Add(Text("依次核对库存、订单、资金和往来，最后由店主确认启用。保存草稿不会改变实际账目或营业状态。"));
        Editor.Children.Add(OpeningCaption(_draft.SavedAtUtc is {} saved?$"已保存至本店数据库 · {saved.ToLocalTime():MM-dd HH:mm} · 可稍后继续":"尚未保存草稿 · 空白表示未盘点，0表示实际为零","OpeningDraftStatus"));
        ResetFinanceInputs();_activeOpeningCard=null;
        RenderOpeningScan();
        if(_showOpeningScan)return;
        Editor.Children.Add(Text("依次完成以下步骤，可点击标题展开或收起，随时保存后继续。最后核对通过后，再单独确认启用。"));
        var tools=new FlexLayout {Wrap=Microsoft.Maui.Layouts.FlexWrap.Wrap};
        var aiHelp=Action("AI 填写指导","OpeningAiOverview",ct=>ShowOpeningAiAsync("review","期初向导整体核对",null,ct));
        aiHelp.Margin=new Thickness(0,4,8,4);tools.Children.Add(aiHelp);
        tools.Children.Add(Action("设置自动备份及外部副本","OpeningBackupSettings",async ct=>
        {
            var shop=CurrentOperationsShop;var root=Shell.Current.CurrentItem.CurrentItem.CurrentItem.Route;
            await Shell.Current.GoToAsync($"//Main/{root}/ShopBackups?shopId={shop.Id}&direct={shop.Direct.ToString().ToLowerInvariant()}");
        }));
        Editor.Children.Add(tools);
        var finance=_draft.Finance;
        var titles=new[]{"启用日期与仓库","录入实物数量与成本","未完成订单","资金余额","往来款项","其他期初项目","汇总核对与启用"};
        var descriptions=new[]{"确认建账日期与库存归属","盘点实物，核对进货成本","核对已有订单、发货与未结款项","按账户核对现金及其他资金","补录应收、应付、预收与预付","登记押金、欠费及预付费用","核对资产负债，确认后正式启用"};
        bool MoneyDone(IReadOnlyList<ShopOpeningMoneyLine> lines)=>lines.All(l=>l.Amount is >0&&l.Confirmed&&!string.IsNullOrWhiteSpace(l.Party)&&!string.IsNullOrWhiteSpace(l.Reference));
        var complete=new[]{_dateConfirmed&&_draft.OpeningDate.Day==1,_draft.Lines.All(l=>l.Confirmed&&l.Quantity.HasValue&&l.UnitCost.HasValue),
            finance?.OrdersConfirmed==true,finance is {FundsConfirmed:true}&&finance.Funds.All(l=>l.Amount.HasValue&&l.Confirmed),
            finance is {BalancesConfirmed:true}&&MoneyDone(finance.Balances),finance is {OtherConfirmed:true}&&MoneyDone(finance.OtherItems),
            !_dirty&&_preview is {UnreviewedOrderCount:0,Finance.Difference:0}};
        for(var i=0;i<titles.Length;i++)
        {
            var active=_step==i;
            var section=new VerticalStackLayout {Spacing=12};
            if(active)
            {
                if(i==0)RenderDraftDate(section);
                else if(i==1)RenderDraftLines(section);
                else if(i==2)RenderOpeningOrders(section);
                else if(i==3)RenderOpeningFunds(section);
                else if(i==4)RenderOpeningMoney(section,false);
                else if(i==5)RenderOpeningMoney(section,true);
                else RenderDraftReview(section);
            }
            var scanIssues=_openingScan?.Issues.Where(issue=>issue.Step==i&&issue.Severity!="Pass").ToArray()??[];
            string status=null;
            if(scanIssues.Length>0){complete[i]=false;status=scanIssues.Any(issue=>issue.Severity=="Blocker")?"需处理":"待核对";}
            if(i==6&&_openingScan is {BlocksActivation:true}){complete[i]=false;status="暂不可启用";}
            var card=OpeningStepCard(i,titles[i],descriptions[i],complete[i],section,status);
            Editor.Children.Add(card);if(active)_activeOpeningCard=card;
        }
        Editor.Children.Add(Text("保存位置：当前店铺的数据库。由本店店主账号在开店向导中读取和修改。","OpeningStorageNotice"));
        Editor.Children.Add(Action("保存至本店数据库，稍后继续","OpeningSaveDraft",SaveDraftAsync));
        if(_state.WriteMode!=0)Editor.Children.Add(Action("退出核对模式，恢复营业","OpeningNormalMode",token=>ChangeModeAsync(0,token)));
    }
    private void RenderDraftDate(VerticalStackLayout content)
    {
        content.Children.Add(Field("启用日期（业务日期留存，实际台账在确认时建立）",_date));
        content.Children.Add(Text("财务期初按月建立，请选择启用月份的1日；正式确认的实际操作时间另外留存。已有当月资金流水或已过账业务时，不允许叠加期初。"));
        content.Children.Add(Action("使用所选月份的1日","OpeningUseMonthStart",token=>{var date=_date.Date??DateTime.Today;_date.Date=new DateTime(date.Year,date.Month,1);DraftChanged();return Task.CompletedTask;}));
        content.Children.Add(Field("期初仓库（默认主仓库）",_warehouse));
        content.Children.Add(Text("准备好商品、实物盘点数量和进货成本。成本与售价、促销价分开；组合销售按组成商品盘点，避免重复计入。"));
        content.Children.Add(Action("下一步：录入期初库存","OpeningNext",token=>{CaptureDraft();_dateConfirmed=true;_step=1;RenderWizard();return Task.CompletedTask;}));
    }
    private void RenderDraftLines(VerticalStackLayout content)
    {
        content.Children.Add(Text("请先在商品列表中完成商品资料修改，再回到本处核对并录入实物数量与成本。","OpeningProductEditNotice"));
        content.Children.Add(Text("逐项填写实存数量和进货成本。原有数据仅供参考；缺货商品也需明确填0。草稿允许留空，启用前须全部核对。"));
        content.Children.Add(Action("用原有数量和成本预填（仍需核对）","OpeningPrefill",token=>
        {CaptureDraft();_draft=_draft with {Lines=_draft.Lines.Select(l=>l with {Quantity=l.Quantity??l.SuggestedQuantity,UnitCost=l.UnitCost??l.SuggestedCost,Confirmed=false}).ToArray()};DraftChanged();RenderWizard();return Task.CompletedTask;}));
        var all=new CheckBox {IsChecked=_draft.Lines.All(l=>l.Confirmed),AutomationId="OpeningConfirmAll"};
        all.CheckedChanged+=(_,e)=>{foreach(var input in _inputs.Values)input.Confirmed.IsChecked=e.Value;DraftChanged();};
        content.Children.Add(new HorizontalStackLayout {Spacing=8,Children={all,Text("我已逐项核对本店全部商品的实存数量和成本")}});
        foreach(var line in _draft.Lines)
        {
            var quantity=new Entry {Text=line.Quantity?.ToString("0.####",CultureInfo.InvariantCulture),Placeholder="尚未盘点",Keyboard=Keyboard.Numeric,AutomationId=$"OpeningQuantity{line.ProductId}"};
            var cost=new Entry {Text=line.UnitCost?.ToString("0.####",CultureInfo.InvariantCulture),Placeholder="待填写进货成本",Keyboard=Keyboard.Numeric,AutomationId=$"OpeningCost{line.ProductId}"};
            var confirmed=new CheckBox {IsChecked=line.Confirmed,AutomationId=$"OpeningConfirmed{line.ProductId}"};
            var amount=Text("",$"OpeningAmount{line.ProductId}");
            void UpdateAmount(){amount.Text=decimal.TryParse(quantity.Text,out var q)&&decimal.TryParse(cost.Text,out var c)?$"成本金额 {(q*c):N2}":"数量、成本待填写";}
            UpdateAmount();
            quantity.TextChanged+=(_,_)=>{confirmed.IsChecked=false;DraftChanged();UpdateAmount();};
            cost.TextChanged+=(_,_)=>{confirmed.IsChecked=false;DraftChanged();UpdateAmount();};
            confirmed.CheckedChanged+=(_,_)=>DraftChanged();
            _inputs[line.ProductId]=(quantity,cost,confirmed);
            var row=new VerticalStackLayout {Spacing=6,Children={Heading(line.Name),Text($"商品 #{line.ProductId} · 原可用数 {line.SuggestedQuantity:0.####} · 参考成本 {line.SuggestedCost:0.####}"),Pair(Field("实存数量",quantity),Field("成本单价",cost)),new HorizontalStackLayout {Spacing=8,Children={confirmed,Text("已盘点并核对成本"),amount}}}};
            content.Children.Add(new Border {Padding=12,Margin=new Thickness(0,4),Content=row,Stroke=Colors.LightGray,StrokeThickness=1});
        }
        content.Children.Add(Action("下一步：核对未完成订单","OpeningNextOrders",token=>{CaptureDraft();_step=2;RenderWizard();return Task.CompletedTask;}));
    }
    private void RenderDraftReview(VerticalStackLayout content)
    {
        content.Children.Add(Text("请核对以下汇总；确认启用需要另行操作。"));
        RenderOpeningFinanceReview(content);
        content.Children.Add(Text($"启用日期 {_draft.OpeningDate:yyyy-MM-dd} · 仓库 {WarehouseDisplay(_draft.WarehouseCode)}\n商品 {_draft.Lines.Count} 项 · 已核对 {_draft.Lines.Count(l=>l.Confirmed&&l.Quantity.HasValue&&l.UnitCost.HasValue)} 项 · 成本合计 {_draft.Lines.Sum(l=>(l.Quantity??0)*(l.UnitCost??0)):N2}"));
        content.Children.Add(Action("保存并核对汇总（不启用）","OpeningPreview",async token=>
        {await PreviewOpeningWithScanAsync(token);}));
        if(_preview is not null)
        {
            content.Children.Add(Text($"核对结果：有实存 {_preview.ProductCount} 项 · 实存总量 {_preview.TotalQuantity:0.####} · 成本 {_preview.TotalCost:N2}\n待处理订单 {_preview.OrderCount} 单 · 未核对 {_preview.UnreviewedOrderCount} 单 · 零成本 {_preview.MissingCostCount} 项","OpeningReviewSummary"));
            content.Children.Add(Text("零成本须确认确为赠品或无成本库存；不得用售价代替成本。启用后保留期初记录，通过正常库存单据修正。"));
            foreach(var line in _preview.Preview) content.Children.Add(Text($"{line.Name} · 实存 {line.QuantityOnHand:0.####} · 预留 {line.QuantityReserved:0.####} · 成本 {line.Amount:N2}"));
            var ack=new CheckBox {IsChecked=_wizardAck,AutomationId="OpeningAcknowledged"};
            ack.CheckedChanged+=(_,e)=>{_wizardAck=e.Value;UpdateWizardApply();};
            content.Children.Add(new HorizontalStackLayout {Spacing=8,Children={ack,Text("我已核对库存、订单、资金、往来及净资产，确认启用本店")}});
        }
        _wizardApply=Action("确认启用库存与财务期初","OpeningApply",ApplyDraftAsync);content.Children.Add(_wizardApply);UpdateWizardApply();
        content.Children.Add(Action("返回核对未完成订单","OpeningOrders",token=>
        {CaptureDraft();_step=2;RenderWizard();return Task.CompletedTask;}));
    }
    private void DraftChanged(){_dirty=true;_preview=null;_wizardAck=false;UpdateWizardApply();}
    internal async Task<bool> ConfirmLeavingOpeningAsync()
    {
        try{CaptureDraft();}
        catch(FormatException error){await DisplayAlertAsync("请先检查录入",error.Message,"返回检查");return false;}
        if(!_dirty)return true;
        var choice=await DisplayActionSheetAsync("开店设置有尚未保存的录入","留在本页",null,"保存后继续","不保存，继续离开");
        if(choice=="不保存，继续离开")return true;
        if(choice!="保存后继续")return false;
        await RunAsync(SaveDraftAsync);
        return !_dirty;
    }
    private static decimal? ParseDraftNumber(Entry input)
    {
        if(string.IsNullOrWhiteSpace(input.Text))return null;
        if(!decimal.TryParse(input.Text,NumberStyles.Number,CultureInfo.InvariantCulture,out var value)||value<0||decimal.Round(value,4)!=value)
            throw new FormatException("数量和成本请输入非负数字，最多四位小数；未盘点可以留空。");
        return value;
    }
    private void CaptureDraft()
    {
        if(_draft is null)return;
        CaptureFinance();
        var lines=_draft.Lines.Select(l=>_inputs.TryGetValue(l.ProductId,out var input)?l with {Quantity=ParseDraftNumber(input.Quantity),UnitCost=ParseDraftNumber(input.Cost),Confirmed=input.Confirmed.IsChecked}:l).ToArray();
        var date=DateOnly.FromDateTime(_date.Date??DateTime.Today);
        if(date!=_draft.OpeningDate||Warehouse()!=_draft.WarehouseCode)DraftChanged();
        _draft=_draft with {OpeningDate=date,WarehouseCode=Warehouse(),Lines=lines};
    }
    private async Task SaveDraftAsync(CancellationToken ct)
    {
        CaptureDraft();
        _draft=await Put<ShopOpeningDraft,ShopOpeningDraft>("/inventory/opening/draft",_draft,ct);
        _dirty=false;_preview=null;_wizardAck=false;
        RenderWizard();Message($"草稿已保存至「{CurrentOperationsShop.Name}」的店铺数据库；实际库存和营业状态未改变。");
    }
    private void UpdateWizardApply(){if(_wizardApply is not null)_wizardApply.IsEnabled=ScanReady&&!_dirty&&_wizardAck&&_preview is {UnreviewedOrderCount:0,Finance.Difference:0}&&Role=="Owner";}
    private async Task ApplyDraftAsync(CancellationToken ct)
    {
        if(!ScanReady){Message("请先重新扫描并处理启用限制；扫描不会自动改账。");return;}
        if(_dirty||!_wizardAck||_preview is not {UnreviewedOrderCount:0,Finance.Difference:0})return;
        if(!await DisplayAlertAsync("确认启用本店库存与财务期初",$"{CurrentOperationsShop.Name} · {_draft.OpeningDate:yyyy-MM-dd}\n库存成本 {_preview.TotalCost:N2} · 资金 {_preview.Finance.Funds:N2}\n净资产 {_preview.Finance.ExpectedEquity:N2}\n确认后同时建立库存台账、资金期初与会计期初，不能重复初始化。是否继续？","确认启用","返回核对"))return;
        await Post<ShopMaintenanceRequest,ShopCapabilitiesDto>("/maintenance",new(1,"店主确认开店库存"),Guid.NewGuid().ToString("N"),ct);
        try
        {
            await Post<ShopOpeningRequest,ShopOpeningResult>("/inventory/opening",new(false,_draft.WarehouseCode,_draft.Revision),null,ct);
        }
        catch
        {
            _state=_state with {WriteMode=1};_preview=null;_wizardAck=false;RenderWizard();
            Message("启用未完成，库存与财务期初均未提交。店铺仍在核对模式，请核对后重试，或恢复正常营业。");
            throw;
        }
        await ChangeModeAsync(0,ct);
        Message("本店库存与财务期初已启用，开店向导已完成。请核对期初记录与资金余额，再配置POS开班。");
    }
}
