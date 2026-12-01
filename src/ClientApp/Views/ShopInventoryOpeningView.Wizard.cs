using System.Globalization;
using eShop.ClientApp.Services.Shops;
using eShop.Shop.API;

namespace eShop.ClientApp.Views;

public sealed partial class ShopInventoryOpeningView
{
    private ShopOpeningDraft _draft;
    private int _step;
    private int _inventoryPage;
    private int _inventoryPageSize = 20;
    private View _inventoryPageSection;
    private bool _dirty, _wizardAck;
    private bool _dateConfirmed;
    private Button _wizardApply;
    private readonly Dictionary<long,(Entry Quantity,Entry Cost,CheckBox Confirmed)> _inputs = new();
    private DatePicker _date = new() { AutomationId="OpeningDate", MaximumDate=DateTime.Today };

    private void ResetWizard(){_showBridge=false;_bridgeReport=null;_draft=null;_partyNames=[];_step=0;_inventoryPage=0;_inventoryPageSize=20;Array.Fill(_moneyPages,0);Array.Fill(_moneyPageSizes,10);_dirty=false;_wizardAck=false;_dateConfirmed=false;_inputs.Clear();}
    private async Task LoadWizardAsync(CancellationToken ct)
    {
        _openingScan=null;_showOpeningScan=true;_showBridge=false;
        _openingScan=await Get<ShopOpeningScan>("/inventory/opening/scan",ct);
        _draft=await Get<ShopOpeningDraft>("/inventory/opening/draft",ct);
        if(_draft.Revision==0)_draft=_draft with {OpeningDate=_openingScan.OpeningDate};
        _partyNames=[];
        try{_partyNames=await Get<string[]>("/inventory/opening/parties",ct);}
        catch(ShopOperationsRequestException){Message("历史往来方暂时无法读取，仍可手工填写。");}
        ct.ThrowIfCancellationRequested();
        _date.Date=_draft.OpeningDate.ToDateTime(TimeOnly.MinValue);
        _warehouse.Text=WarehouseDisplay(_draft.WarehouseCode);
        _dateConfirmed=_draft.SavedAtUtc.HasValue;
        await RefreshOpeningOrderCheckAsync(ct);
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
        welcome.Margin=new Thickness(0,2,0,4);
        var tools=new HorizontalStackLayout {Spacing=8};
        tools.Children.Add(OpeningTool("AI","OpeningAiOverview","AI 辅助填写：依据本店上下文和平台规则提供建议",
            ct=>ShowOpeningAiAsync("review","期初向导整体核对",null,ct),40));
        tools.Children.Add(OpeningTool("⋯","OpeningMoreTools","更多开店工具：备份设置",async ct=>
        {
            var choice=await DisplayActionSheetAsync("开店工具","取消",null,"备份设置");
            if(choice!="备份设置")return;
            ct.ThrowIfCancellationRequested();
            var shop=CurrentOperationsShop;var root=Shell.Current.CurrentItem.CurrentItem.CurrentItem.Route;
            await Shell.Current.GoToAsync($"//Main/{root}/ShopBackups?shopId={shop.Id}&direct={shop.Direct.ToString().ToLowerInvariant()}");
        },40));
        Editor.Children.Add(OpeningHeader(welcome,tools));
        Editor.Children.Add(Text("依次核对库存、订单、资金和往来，最后由店主确认启用。保存草稿不会改变实际账目或营业状态。"));
        Editor.Children.Add(OpeningCaption(_draft.SavedAtUtc is {} saved?$"已保存至本店数据库 · {saved.ToLocalTime():MM-dd HH:mm} · 可稍后继续":"尚未保存草稿 · 空白表示未盘点，0表示实际为零","OpeningDraftStatus"));
        ResetFinanceInputs();_activeOpeningCard=null;
        RenderOpeningScan();
        if(_showBridge){RenderBridgePanel();return;}
        if(_showOpeningScan)return;
        Editor.Children.Add(Text("依次完成以下步骤，可点击标题展开或收起，随时保存后继续。最后核对通过后，再单独确认启用。"));
        var finance=BridgeDisplayFinance(_draft);
        var titles=new[]{"启用日期与仓库","录入实物数量与成本","未完成订单","资金余额","往来款项","其他期初项目","汇总核对与启用"};
        var descriptions=new[]{"确认建账日期与库存归属","盘点实物，核对进货成本","核对已有订单、发货与未结款项","按账户核对现金及其他资金","补录应收、应付、预收与预付","登记押金、欠费及预付费用","核对资产负债，确认后正式启用"};
        bool MoneyDone(IReadOnlyList<ShopOpeningMoneyLine> lines)=>lines.All(l=>l.Amount is >0&&l.Confirmed&&!string.IsNullOrWhiteSpace(l.Party)&&!string.IsNullOrWhiteSpace(l.Reference));
        var complete=new[]{_dateConfirmed&&_draft.OpeningDate.Day==1,_draft.Lines.All(l=>l.Confirmed&&l.Quantity.HasValue&&l.UnitCost.HasValue),
            finance?.OrdersConfirmed==true&&_unreviewedOpeningOrders==0,finance is {FundsConfirmed:true}&&finance.Funds.All(l=>l.Amount.HasValue&&l.Confirmed),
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
            var status=i==2?OpeningOrderCheckStatus:null;
            if(scanIssues.Length>0){complete[i]=false;status=scanIssues.Any(issue=>issue.Severity=="Blocker")?"需处理":"待核对";}
            if(i==6&&_openingScan is {BlocksActivation:true}){complete[i]=false;status="暂不可启用";}
            var card=OpeningStepCard(i,titles[i],descriptions[i],complete[i],section,status);
            Editor.Children.Add(card);if(active)_activeOpeningCard=card;
        }
        var footer=new VerticalStackLayout {Spacing=10};
        footer.Children.Add(OpeningCaption("草稿保存在本店数据库，保存不会正式启用。","OpeningStorageNotice"));
        var footerActions=new FlexLayout {Wrap=Microsoft.Maui.Layouts.FlexWrap.Wrap};
        void AddFooterAction(Button button,bool primary=false)
        {
            button.WidthRequest=button.MinimumWidthRequest=208;
            button.HeightRequest=button.MinimumHeightRequest=44;
            button.Padding=new Thickness(12,0);button.Margin=new Thickness(0,0,12,8);
            if(primary){button.BackgroundColor=Color.FromArgb("#167451");button.TextColor=Colors.White;button.BorderWidth=0;button.FontAttributes=FontAttributes.Bold;}
            footerActions.Children.Add(button);
        }
        AddFooterAction(Action("保存草稿，稍后继续","OpeningSaveDraft",SaveDraftAsync),true);
        if(_state.WriteMode!=0)
            AddFooterAction(Action("退出核对，恢复营业","OpeningNormalMode",token=>ChangeModeAsync(0,token)));
        footer.Children.Add(footerActions);
        Editor.Children.Add(OpeningPanel(footer,"#F8FAFC"));
    }
    private void RenderDraftDate(VerticalStackLayout content)
    {
        content.Children.Add(Field(_draft.Finance is not null?"财务期初日期（建账月份的1日，实际操作时间另行留存）":"启用日期",_date));
        content.Children.Add(Text("财务期初按月建立，请选择启用月份的1日；正式确认的实际操作时间另外留存。已有当月资金流水或已过账业务时，不允许叠加期初。"));
        var dateWarning=Text("","OpeningDateWarning");
        dateWarning.TextColor=Color.FromArgb("#B45309");
        void RefreshDateWarning()
        {
            dateWarning.Text=InventoryOpeningGuide.OpeningDateIssue(DateOnly.FromDateTime(_date.Date??DateTime.Today),_draft.Finance is not null);
            dateWarning.IsVisible=!string.IsNullOrEmpty(dateWarning.Text);
        }
        RefreshDateWarning();content.Children.Add(dateWarning);
        _date.DateSelected+=(_,_)=>{RefreshDateWarning();_dateConfirmed=false;DraftChanged();};
        content.Children.Add(Action("使用所选月份的1日","OpeningUseMonthStart",token=>{var date=_date.Date??DateTime.Today;_date.Date=new DateTime(date.Year,date.Month,1);DraftChanged();return Task.CompletedTask;}));
        content.Children.Add(Field("期初仓库（默认主仓库）",_warehouse));
        content.Children.Add(Text("准备好商品、实物盘点数量和进货成本。成本与售价、促销价分开；组合销售按组成商品盘点，避免重复计入。"));
        content.Children.Add(Action("下一步：录入期初库存","OpeningNext",async token=>{if(!await CheckOpeningDateAsync())return;_dateConfirmed=true;_step=1;RenderWizard();}));
    }
    private void RenderDraftLines(VerticalStackLayout content)
    {
        _inventoryPage=Math.Clamp(_inventoryPage,0,InventoryPageCount-1);
        var pageLines=_draft.Lines.Skip(_inventoryPage*_inventoryPageSize).Take(_inventoryPageSize).ToArray();
        content.Children.Add(Text("请先在商品列表中完成商品资料修改，再回到本处核对并录入实物数量与成本。","OpeningProductEditNotice"));
        content.Children.Add(Text("逐项填写实存数量和进货成本。原有数据仅供参考；缺货商品也需明确填0。草稿允许留空，启用前须全部核对。"));
        content.Children.Add(Action("全部商品用原有数量和成本预填（仍需核对）","OpeningPrefill",token=>
        {CaptureDraft();_draft=_draft with {Lines=_draft.Lines.Select(l=>l with {Quantity=l.Quantity??l.SuggestedQuantity,UnitCost=l.UnitCost??l.SuggestedCost,Confirmed=false}).ToArray()};DraftChanged();RenderWizard();return Task.CompletedTask;}));
        content.Children.Add(Text("翻页保留本次录入；退出前请保存草稿。批量核对只作用于当前页。"));
        _inventoryPageSection=InventoryPager("Top");
        content.Children.Add(_inventoryPageSection);
        var pageTotal=Text("","OpeningPageCostTotal");
        var allTotal=Text("","OpeningAllCostTotal");
        var bottomTotal=Text("","OpeningBottomCostTotal");
        pageTotal.FontAttributes=allTotal.FontAttributes=bottomTotal.FontAttributes=FontAttributes.Bold;
        void UpdateTotals()
        {
            string Total(IEnumerable<ShopOpeningDraftLine> lines,string caption)
            {
                decimal sum=0;var pending=0;
                foreach(var line in lines)
                {
                    decimal? quantity=line.Quantity,cost=line.UnitCost;
                    if(_inputs.TryGetValue(line.ProductId,out var input))
                    {
                        try{quantity=ParseDraftNumber(input.Quantity);cost=ParseDraftNumber(input.Cost);}
                        catch(FormatException){pending++;continue;}
                    }
                    if(!quantity.HasValue||!cost.HasValue){pending++;continue;}
                    try{sum+=quantity.Value*cost.Value;}
                    catch(OverflowException){return $"{caption}：金额超出范围，请检查数量与成本";}
                }
                return pending==0?$"{caption}：{sum:N2}":$"{caption}（已完整录入部分）：{sum:N2} · {pending} 项待填写或修正";
            }
            pageTotal.Text=Total(pageLines,"本页成本合计");
            allTotal.Text=Total(_draft.Lines,"全部商品成本合计");
            bottomTotal.Text=$"{pageTotal.Text}\n{allTotal.Text}";
        }
        content.Children.Add(new Border {Padding=12,BackgroundColor=Color.FromArgb("#EFF6FF"),Stroke=Color.FromArgb("#BFDBFE"),Content=new VerticalStackLayout {Spacing=6,Children={pageTotal,allTotal}}});
        var all=new CheckBox {IsChecked=pageLines.Length>0&&pageLines.All(l=>l.Confirmed),IsEnabled=pageLines.Length>0,AutomationId="OpeningConfirmAll"};
        void ConfirmPage(object sender,CheckedChangedEventArgs e)
        {foreach(var input in _inputs.Values)input.Confirmed.IsChecked=e.Value;DraftChanged();}
        all.CheckedChanged+=ConfirmPage;
        content.Children.Add(new HorizontalStackLayout {Spacing=8,Children={all,Text("我已逐项核对本页商品的实存数量和成本")}});
        foreach(var line in pageLines)
        {
            var quantity=new Entry {Text=line.Quantity?.ToString("0.####",CultureInfo.InvariantCulture),Placeholder="尚未盘点",Keyboard=Keyboard.Numeric,AutomationId=$"OpeningQuantity{line.ProductId}"};
            var cost=new Entry {Text=line.UnitCost?.ToString("0.####",CultureInfo.InvariantCulture),Placeholder="待填写进货成本",Keyboard=Keyboard.Numeric,AutomationId=$"OpeningCost{line.ProductId}"};
            var confirmed=new CheckBox {IsChecked=line.Confirmed,AutomationId=$"OpeningConfirmed{line.ProductId}"};
            var amount=Text("",$"OpeningAmount{line.ProductId}");
            void UpdateAmount()
            {
                try
                {
                    var q=ParseDraftNumber(quantity);var c=ParseDraftNumber(cost);
                    amount.Text=q.HasValue&&c.HasValue?$"成本金额 {(q.Value*c.Value):N2}":"数量、成本待填写";
                }
                catch(FormatException){amount.Text="请检查数量、成本格式";}
                catch(OverflowException){amount.Text="金额超出范围，请检查数量与成本";}
            }
            UpdateAmount();
            void RefreshPageConfirmation()
            {
                // Updating the aggregate must not clear the other rows' confirmations.
                all.CheckedChanged-=ConfirmPage;
                all.IsChecked=_inputs.Values.All(input=>input.Confirmed.IsChecked);
                all.CheckedChanged+=ConfirmPage;
            }
            quantity.TextChanged+=(_,_)=>{confirmed.IsChecked=false;DraftChanged();UpdateAmount();RefreshPageConfirmation();UpdateTotals();};
            cost.TextChanged+=(_,_)=>{confirmed.IsChecked=false;DraftChanged();UpdateAmount();RefreshPageConfirmation();UpdateTotals();};
            confirmed.CheckedChanged+=(_,_)=>{DraftChanged();RefreshPageConfirmation();};
            _inputs[line.ProductId]=(quantity,cost,confirmed);
            var row=new VerticalStackLayout {Spacing=6,Children={Heading(line.Name),Text($"商品 #{line.ProductId} · 原可用数 {line.SuggestedQuantity:0.####} · 参考成本 {line.SuggestedCost:0.####}"),Pair(Field("实存数量",quantity),Field("成本单价",cost)),new HorizontalStackLayout {Spacing=8,Children={confirmed,Text("已盘点并核对成本"),amount}}}};
            content.Children.Add(new Border {Padding=12,Margin=new Thickness(0,4),Content=row,Stroke=Colors.LightGray,StrokeThickness=1});
        }
        UpdateTotals();
        content.Children.Add(bottomTotal);
        content.Children.Add(InventoryPager("Bottom"));
        content.Children.Add(Action("下一步：核对未完成订单","OpeningNextOrders",token=>{CaptureDraft();_step=2;RenderWizard();return Task.CompletedTask;}));
    }
    private int InventoryPageCount=>Math.Max(1,(_draft.Lines.Count+_inventoryPageSize-1)/_inventoryPageSize);
    private View InventoryPager(string position)
    {
        var count=_draft.Lines.Count;
        var start=count==0?0:_inventoryPage*_inventoryPageSize+1;
        var end=Math.Min(count,(_inventoryPage+1)*_inventoryPageSize);
        var panel=new VerticalStackLayout {Spacing=6,AutomationId=$"OpeningPager{position}"};
        panel.Children.Add(Text($"共 {count} 项 · 第 {_inventoryPage+1} / {InventoryPageCount} 页 · 显示 {start}–{end} 项",$"OpeningPageSummary{position}"));
        var buttons=new FlexLayout {Wrap=Microsoft.Maui.Layouts.FlexWrap.Wrap,AlignItems=Microsoft.Maui.Layouts.FlexAlignItems.Center};
        void Add(string label,string suffix,int page,bool enabled)
        {
            var button=Action(label,$"OpeningPage{suffix}{position}",ct=>ChangeInventoryPageAsync(page,_inventoryPageSize,ct));
            button.IsEnabled=enabled;button.Margin=new Thickness(0,0,6,6);buttons.Children.Add(button);
        }
        Add("首页","First",0,_inventoryPage>0);
        Add("上一页","Previous",_inventoryPage-1,_inventoryPage>0);
        Add("下一页","Next",_inventoryPage+1,_inventoryPage<InventoryPageCount-1);
        Add("末页","Last",InventoryPageCount-1,_inventoryPage<InventoryPageCount-1);
        panel.Children.Add(buttons);
        if(position=="Top")
        {
            var sizes=new[]{10,20,50};
            var picker=new Picker {Title="每页数量",AutomationId="OpeningPageSize",WidthRequest=150,HorizontalOptions=LayoutOptions.Start};
            foreach(var size in sizes)picker.Items.Add($"每页 {size} 项");
            picker.SelectedIndex=Array.IndexOf(sizes,_inventoryPageSize);
            picker.SelectedIndexChanged+=async(_,_)=>
            {
                if(picker.SelectedIndex<0)return;
                var size=sizes[picker.SelectedIndex];
                await RunAsync(ct=>ChangeInventoryPageAsync(_inventoryPage*_inventoryPageSize/size,size,ct));
            };
            panel.Children.Add(picker);
        }
        return panel;
    }
    private async Task ChangeInventoryPageAsync(int page,int size,CancellationToken ct)
    {
        CaptureDraft(); // Merge visible rows into the entire draft before disposing their controls.
        _inventoryPageSize=size;_inventoryPage=page;
        RenderWizard();
        await ScrollToMeasuredContentAsync(_inventoryPageSection,ct);
    }
    private void RenderDraftReview(VerticalStackLayout content)
    {
        content.Children.Add(Text("请核对以下汇总；确认启用需要另行操作。"));
        RenderOpeningFinanceReview(content);
        content.Children.Add(Text($"启用日期 {_draft.OpeningDate:yyyy-MM-dd} · 仓库 {WarehouseDisplay(_draft.WarehouseCode)}\n商品 {_draft.Lines.Count} 项 · 已核对 {_draft.Lines.Count(l=>l.Confirmed&&l.Quantity.HasValue&&l.UnitCost.HasValue)} 项 · 成本合计 {_draft.Lines.Sum(l=>(l.Quantity??0)*(l.UnitCost??0)):N2}"));
        content.Children.Add(Action("保存并核对汇总（不启用）","OpeningPreview",async token=>
        {
            if(!await CheckOpeningDateAsync()||!await CheckOpeningOrdersAsync(token))return;
            await PreviewOpeningWithScanAsync(token);
        }));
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
    }
    private void DraftChanged(){if(_draft?.Bridge is not null)_draft=_draft with {Bridge=null};_dirty=true;_preview=null;_wizardAck=false;UpdateWizardApply();}
    private async Task<bool> CheckOpeningDateAsync()
    {
        CaptureDraft();
        var issue=InventoryOpeningGuide.OpeningDateIssue(_draft.OpeningDate,_draft.Finance is not null);
        if(issue is null)return true;
        _dateConfirmed=false;_step=0;_preview=null;_wizardAck=false;
        RenderWizard();Message(issue);await ScrollToPageStartAsync();return false;
    }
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
