using System.Globalization;
using eShop.Shop.API;

namespace eShop.ClientApp.Views;

public sealed partial class ShopInventoryOpeningView
{
    private readonly Dictionary<long,(Entry Amount,CheckBox Confirmed)> _fundInputs=new();
    private readonly Dictionary<Guid,(Picker Kind,Entry Party,Entry Reference,Entry Amount,DatePicker Due,Entry Note,CheckBox Confirmed)> _moneyInputs=new();
    private Entry _equityInput;
    private VerticalStackLayout _openingOrderRows;
    private readonly Dictionary<string,CheckBox> _financeChecks=new();
    private static readonly string[] BalanceCodes=["Receivable","Payable","AdvancePaid","AdvanceReceived"];
    private static readonly string[] BalanceNames=["客户欠款（应收）","供应商欠款（应付）","已预付给对方","已预收客户款"];
    private static readonly string[] OtherCodes=["DepositPaid","DepositReceived","AccruedExpense","PrepaidExpense","SettledExpense"];
    private static readonly string[] OtherNames=["已付押金（应收回）","已收押金（应退还）","尚未支付的费用","预付费用（尚未耗用）","已结清历史费用（只留说明）"];
    private void ResetFinanceInputs(){_fundInputs.Clear();_moneyInputs.Clear();_financeChecks.Clear();_equityInput=null;_openingOrderRows=null;}
    private void FinanceChanged()
    {
        if(_draft.Finance is {} f)_draft=_draft with {Finance=f with {EquityConfirmed=false}};
        if(_draft.Finance is {} current)
            foreach(var (id,value) in new[]{("OpeningEquityConfirmed",current.EquityConfirmed),("OpeningFundsConfirmed",current.FundsConfirmed),
                ("OpeningBalancesConfirmed",current.BalancesConfirmed),("OpeningOtherConfirmed",current.OtherConfirmed)})
                if(_financeChecks.TryGetValue(id,out var check)&&check.IsChecked!=value)check.IsChecked=value;
        DraftChanged();
    }
    private void AddCheck(VerticalStackLayout content,string text,string id,bool value,Action<bool> change)
    {
        var check=new CheckBox {IsChecked=value,AutomationId=id};
        _financeChecks[id]=check;
        check.CheckedChanged+=(_,e)=>{change(e.Value);DraftChanged();};
        content.Children.Add(new HorizontalStackLayout {Spacing=8,Children={check,Text(text)}});
    }
    private void NextFinance(VerticalStackLayout content,string title,int step)
        =>content.Children.Add(Action(title,$"OpeningNext{step}",token=>{CaptureDraft();_step=step;RenderWizard();return Task.CompletedTask;}));

    private void RenderOpeningOrders(VerticalStackLayout content)
    {
        var f=_draft.Finance;
        if(f is null){content.Children.Add(Text("请刷新向导以读取资金和未完成订单。"));return;}
        content.Children.Add(Text(OpeningOrderCheckStatus,"OpeningOrderCheckStatus"));
        content.Children.Add(Action("刷新订单核对状态","OpeningRefreshOrderCheck",async ct=>{CaptureDraft();await RefreshOpeningOrderCheckAsync(ct);RenderWizard();}));
        content.Children.Add(Text("核对启用前已有的待发货订单、应收款和应付款。订单金额不等于未收款；已有往来只结转一次，不再补录。旧系统的欠款、预收或预付，请在后续步骤按原单据编号登记。"));
        if(f.ExistingItems.Count==0)content.Children.Add(Text("本系统暂无待处理订单和未清应收、应付。仍需确认是否有系统外的历史款项。"));
        foreach(var item in f.ExistingItems)
            content.Children.Add(Text($"{(item.Kind=="Order"?"待处理订单":item.Kind=="Receivable"?"已有应收":"已有应付")} · {item.Reference}\n往来方 {item.Party} · 金额 {item.Amount:N2}"));
        content.Children.Add(Action("核对订单发货与库存预留","OpeningReviewOrders",async token=>
        {CaptureDraft();if(_state.WriteMode!=1){Message("核对库存预留前需先暂停正常业务；可先保存草稿，最后再进入核对模式。");return;}await LoadOrdersAsync(0,token);}));
        if(_state.WriteMode!=1)content.Children.Add(Action("暂停营业，进入订单核对模式","OpeningOrdersMode",async token=>
        {if(await DisplayAlertAsync("核对已有订单","将暂停本店业务写入，但不会启用库存或财务期初。是否进入核对模式？","进入核对","取消")){CaptureDraft();if(_dirty)await SaveDraftAsync(token);await ChangeModeAsync(1,token);}}));
        _openingOrderRows=new VerticalStackLayout {Spacing=8};content.Children.Add(_openingOrderRows);
        AddCheck(content,"我已核对已有订单及款项；如无，确认本系统无待处理项目","OpeningOrdersConfirmed",f.OrdersConfirmed,
            value=>{_draft=_draft with {Finance=_draft.Finance with {OrdersConfirmed=value,EquityConfirmed=false}};RenderWizard();});
        content.Children.Add(Action("下一步：核对资金余额","OpeningNext3",async ct=>
        {if(!await CheckOpeningOrdersAsync(ct))return;CaptureDraft();_step=3;RenderWizard();}));
    }
    private void RenderOpeningFunds(VerticalStackLayout content)
    {
        if(_draft.Bridge is not null){RenderBridgeFunds(content);return;}
        var f=_draft.Finance;if(f is null)return;
        if(_openingScan?.Path=="ExistingBusiness")
        {
            var notice=Text("本店已有期初后的业务，当前只能核查并补全草稿，不能直接启用。以下旧草稿字段是启用时实际余额，不是切点前余额；不要根据扫描中的账内0直接填零。期初切点的实际余额仍需单独核实。","OpeningExistingFundNotice");
            content.Children.Add(new Border {Content=notice,Padding=12,Stroke=Color.FromArgb("#F59E0B")});
        }
        content.Children.Add(Text("填写启用时实际持有的余额，空白表示尚未核对，0表示确实没有。这里只补齐与系统原余额的差额，不重复累计已有款项。现金、银行、微信和支付宝请分别使用独立资金账户。"));
        content.Children.Add(Text("账户名称及类型在「资金流 → 账户和流水」维护；新增或变更账户后，请重新打开向导核对。"));
        foreach(var line in f.Funds)
        {
            var amount=new Entry {Text=line.Amount?.ToString("0.####",CultureInfo.InvariantCulture),Keyboard=Keyboard.Numeric,Placeholder="待核对余额",AutomationId=$"OpeningFundAmount{line.AccountId}"};
            var confirmed=new CheckBox {IsChecked=line.Confirmed,AutomationId=$"OpeningFundConfirmed{line.AccountId}"};
            var adjustment=Text("",$"OpeningFundAdjustment{line.AccountId}");
            void RefreshAdjustment()
            {
                var valid=decimal.TryParse(amount.Text,NumberStyles.Number,CultureInfo.InvariantCulture,out var actual)
                    &&actual>=0&&decimal.Round(actual,4)==actual;
                adjustment.Text=string.IsNullOrWhiteSpace(amount.Text)?"调整差额：待填写实际余额后计算"
                    :!valid?"调整差额：请输入非负金额，最多四位小数"
                    :OpeningFundAdjustmentText(line.CurrentBalance,actual);
                var warning=valid&&actual<line.CurrentBalance;
                adjustment.FontAttributes=warning?FontAttributes.Bold:FontAttributes.None;
                adjustment.SetAppThemeColor(Label.TextColorProperty,Color.FromArgb(warning?"#B45309":"#475569"),Color.FromArgb(warning?"#FBBF24":"#CBD5E1"));
            }
            RefreshAdjustment();
            amount.TextChanged+=(_,_)=>{RefreshAdjustment();confirmed.IsChecked=false;_draft=_draft with {Finance=_draft.Finance with {FundsConfirmed=false,NoFunds=false}};FinanceChanged();};
            confirmed.CheckedChanged+=(_,_)=>{_draft=_draft with {Finance=_draft.Finance with {FundsConfirmed=false}};FinanceChanged();};
            _fundInputs[line.AccountId]=(amount,confirmed);
            content.Children.Add(new Border {Padding=12,Stroke=Colors.LightGray,Content=new VerticalStackLayout {Spacing=7,Children={
                Heading(line.Name=="CASH"?"现金":line.Name=="PLATFORM"?"平台钱包":line.Name),Text($"系统已有余额 {line.CurrentBalance:N2} · CNY"),
                Field("启用时实际余额",amount),adjustment,new HorizontalStackLayout {Spacing=8,Children={confirmed,Text("本账户余额已核对")}}}}});
        }
        content.Children.Add(Action("所有账户实际余额均为零（批量填写）","OpeningNoFunds",async token=>
        {CaptureDraft();var funds=_draft.Finance.Funds;
            var changes=string.Join("\n",funds.Where(l=>l.CurrentBalance!=0).Select(l=>
                $"{(l.Name=="CASH"?"现金":l.Name=="PLATFORM"?"平台钱包":l.Name)}：系统已有 {l.CurrentBalance:#,##0.00##} CNY → 实际 0.00 CNY。{OpeningFundAdjustmentText(l.CurrentBalance,0)}"));
            if(funds.Any(l=>l.CurrentBalance!=0||l.Amount is >0)
                &&!await DisplayAlertAsync("批量填写零余额",$"这会将所有账户的实际余额填写为0，并标记已核对。\n{(changes.Length>0?changes:"草稿中已填写的非零实际余额也将被替换为0。")}\n请仅在所有账户实际确实没有资金时继续；不是沿用系统已有余额。当前只修改草稿，不立即调整资金，正式启用时才按差额入账。","全部实际为零，填写","返回核对"))return;
            _draft=_draft with {Finance=_draft.Finance with {NoFunds=true,FundsConfirmed=true,EquityConfirmed=false,
            Funds=_draft.Finance.Funds.Select(l=>l with {Amount=0,Confirmed=true}).ToArray()}};DraftChanged();RenderWizard();}));
        AddCheck(content,"资金余额已逐账户核对（全部为0时也须明确确认）","OpeningFundsConfirmed",f.FundsConfirmed,value=>
        {CaptureFinance();var current=_draft.Finance;_draft=_draft with {Finance=current with {FundsConfirmed=value,NoFunds=current.Funds.All(l=>l.Amount==0),EquityConfirmed=false}};});
        NextFinance(content,"下一步：核对往来款项",4);
    }
    private static string OpeningFundAdjustmentText(decimal current,decimal actual)
    {
        var delta=actual-current;
        return delta==0?"调整差额：0.00 CNY，无需调整"
            :$"调整差额：{(delta>0?"+":"−")}{Math.Abs(delta):#,##0.00##} CNY。{(actual==0&&current>0?"实际余额设为0，":"")}正式启用时将{(delta>0?"补记":"冲减")} {Math.Abs(delta):#,##0.00##} CNY（当前仅为草稿）。";
    }
    private void RenderOpeningMoney(VerticalStackLayout content,bool other)
    {
        var f=_draft.Finance;if(f is null)return;
        var lines=other?f.OtherItems:f.Balances;
        var pageIndex=other?1:0;
        _moneyPages[pageIndex]=Math.Clamp(_moneyPages[pageIndex],0,MoneyPageCount(other)-1);
        var pageLines=lines.Skip(_moneyPages[pageIndex]*_moneyPageSizes[pageIndex]).Take(_moneyPageSizes[pageIndex]).ToArray();
        var guidance=Text(other
            ?"登记押金、未付租金／水电／工资及预付费用。已结清的历史费用只留说明，不再支出；预付费用与欠费分开，不重复扣减现金。"
            :"仅补录本系统尚未记录的客户欠款、供应商欠款、预收和预付。填写往来方、原单据编号和未结余额，不能把原订单全额当作未结余额。");
        var help=new Grid {ColumnDefinitions=[new(GridLength.Star),new(GridLength.Auto)],ColumnSpacing=8};
        help.Add(guidance);help.Add(Action("？",other?"OpeningOtherAuxiliaryHelp":"OpeningBalanceAuxiliaryHelp",ct=>ShowAuxiliaryPickerAsync(other,null,ct)),1,0);
        content.Children.Add(help);
        var codes=other?OtherCodes:BalanceCodes;var names=other?OtherNames:BalanceNames;
        content.Children.Add(Text("翻页保留录入、原单据照片和核对状态；退出前请保存草稿。底部的整体核对包含全部页，请检查完所有明细后再确认。"));
        _moneyPageAnchor=MoneyPager(other,"Top");content.Children.Add(_moneyPageAnchor);
        var totals=Text("",other?"OpeningOtherPageTotals":"OpeningBalancePageTotals");
        var bottomTotals=Text("",other?"OpeningOtherBottomTotals":"OpeningBalanceBottomTotals");
        void RefreshTotals()
        {
            string Summary(IEnumerable<ShopOpeningMoneyLine> items)
            {
                var values=new decimal[codes.Length];var pending=0;
                foreach(var item in items)
                {
                    var kind=item.Kind;var amount=item.Amount;
                    if(_moneyInputs.TryGetValue(item.LineKey,out var input))
                    {
                        kind=input.Kind.SelectedIndex>=0?codes[input.Kind.SelectedIndex]:kind;
                        try{amount=ParseDraftNumber(input.Amount);}catch(FormatException){pending++;continue;}
                    }
                    var index=Array.IndexOf(codes,kind);
                    if(!amount.HasValue||index<0){pending++;continue;}
                    try{values[index]+=amount.Value;}catch(OverflowException){return "金额超出范围，请检查录入";}
                }
                return string.Join(" · ",names.Select((name,i)=>$"{name} {values[i]:N2}"))+(pending>0?$" · {pending} 项待填写或修正（金额仅含完整录入部分）":"");
            }
            totals.Text=$"本页金额（CNY）：{Summary(pageLines)}\n全部明细金额（CNY）：{Summary(lines)}";
            bottomTotals.Text=totals.Text;
        }
        content.Children.Add(new Border {Padding=12,BackgroundColor=Color.FromArgb("#EFF6FF"),Stroke=Color.FromArgb("#BFDBFE"),Content=totals});
        foreach(var line in pageLines)
        {
            var kind=new Picker {ItemsSource=names,SelectedIndex=Array.IndexOf(codes,line.Kind),AutomationId=$"OpeningMoneyKind{line.LineKey:N}"};
            var party=new Entry {Text=line.Party,Placeholder="客户／供应商／房东等",MaxLength=100};
            var reference=new Entry {Text=line.Reference,Placeholder="原单据编号（同一单据不可重复）",MaxLength=100};
            party.AutomationId=$"OpeningParty{line.LineKey:N}";reference.AutomationId=$"OpeningReference{line.LineKey:N}";
            var amount=new Entry {Text=line.Amount?.ToString("0.####",CultureInfo.InvariantCulture),Keyboard=Keyboard.Numeric,Placeholder="实际未结或预付金额"};
            var due=new DatePicker {Date=line.DueDate?.ToDateTime(TimeOnly.MinValue)};
            var note=new Entry {Text=line.Note,Placeholder="用途、费用所属期间等",MaxLength=500};
            var confirmed=new CheckBox {IsChecked=line.Confirmed};
            void Changed(){confirmed.IsChecked=false;_draft=_draft with {Finance=other?_draft.Finance with {OtherConfirmed=false}:_draft.Finance with {BalancesConfirmed=false}};FinanceChanged();RefreshTotals();}
            foreach(var entry in new[]{party,reference,amount,note})entry.TextChanged+=(_,_)=>Changed();
            kind.SelectedIndexChanged+=(_,_)=>Changed();due.DateSelected+=(_,_)=>Changed();confirmed.CheckedChanged+=(_,_)=>FinanceChanged();
            _moneyInputs[line.LineKey]=(kind,party,reference,amount,due,note,confirmed);
            var auxiliary=Action(AuxiliaryCaption(line),$"OpeningAuxiliary{line.LineKey:N}",ct=>ShowAuxiliaryPickerAsync(other,line.LineKey,ct));
            kind.SelectedIndexChanged+=(_,_)=>
            {
                var current=_draft.Finance;
                _draft=_draft with {Finance=other
                    ?current with {OtherItems=current.OtherItems.Select(l=>l.LineKey==line.LineKey?l with {AuxiliaryCode=null}:l).ToArray()}
                    :current with {Balances=current.Balances.Select(l=>l.LineKey==line.LineKey?l with {AuxiliaryCode=null}:l).ToArray()}};
                auxiliary.Text="选择常用辅助科目（可选）";
            };
            var photoActions=PhotoActions(line,other);
            var document=new Grid {ColumnDefinitions=[new(GridLength.Star),new(GridLength.Auto)],ColumnSpacing=8};
            document.Add(reference);document.Add(photoActions,1,0);
            var row=new VerticalStackLayout {Spacing=8,Children={auxiliary,Field("项目类型",kind),Pair(Field("往来方",PartyCompletion(party)),Field("原单据编号与照片",document)),
                Pair(Field("金额（CNY）",amount),Field("到期／结清日期",due)),Field("说明",note),new HorizontalStackLayout {Spacing=8,Children={confirmed,Text("本项已核对，未与已有账目重复")}}}};
            AddPhotoPreviews(row,line,other);
            row.Children.Add(Action("移除此项",$"OpeningRemove{line.LineKey:N}",async token=>
            {if(!await DisplayAlertAsync("移除期初草稿项","仅移除此处草稿明细，不会删除原单据。","移除","保留"))return;CaptureDraft();var current=_draft.Finance;
                _draft=_draft with {Finance=other?current with {OtherItems=current.OtherItems.Where(l=>l.LineKey!=line.LineKey).ToArray(),OtherConfirmed=false,NoOther=false,EquityConfirmed=false}
                    :current with {Balances=current.Balances.Where(l=>l.LineKey!=line.LineKey).ToArray(),BalancesConfirmed=false,NoBalances=false,EquityConfirmed=false}};DraftChanged();RenderWizard();}));
            content.Children.Add(new Border {Padding=12,Stroke=Colors.LightGray,Content=row});
        }
        RefreshTotals();content.Children.Add(bottomTotals);content.Children.Add(MoneyPager(other,"Bottom"));
        content.Children.Add(Action(other?"添加其他期初项目":"添加历史往来款项",other?"OpeningAddOther":"OpeningAddBalance",async token=>
        {CaptureDraft();var current=_draft.Finance;var line=new ShopOpeningMoneyLine(Guid.NewGuid(),codes[0],"","",null);
            _draft=_draft with {Finance=other?current with {OtherItems=current.OtherItems.Append(line).ToArray(),OtherConfirmed=false,NoOther=false,EquityConfirmed=false}
                :current with {Balances=current.Balances.Append(line).ToArray(),BalancesConfirmed=false,NoBalances=false,EquityConfirmed=false}};ShowMoneyLinePage(other,line.LineKey);DraftChanged();RenderWizard();await ScrollToMeasuredContentAsync(_moneyPageAnchor,token);}));
        AddCheck(content,lines.Count==0?(other?"确认无其他期初项目":"确认无需要补录的历史往来款项"):(other?"其他期初项目已逐项核对（全部页）":"补录往来款项已逐项核对（全部页）"),
            other?"OpeningOtherConfirmed":"OpeningBalancesConfirmed",other?f.OtherConfirmed:f.BalancesConfirmed,value=>
            {_draft=_draft with {Finance=other?_draft.Finance with {OtherConfirmed=value,NoOther=lines.Count==0&&value,EquityConfirmed=false}
                :_draft.Finance with {BalancesConfirmed=value,NoBalances=lines.Count==0&&value,EquityConfirmed=false}};});
        NextFinance(content,other?"下一步：汇总核对":"下一步：其他期初项目",other?6:5);
    }

    private void CaptureFinance()
    {
        if(_draft.Finance is not {} f)return;
        ShopOpeningMoneyLine Capture(ShopOpeningMoneyLine line,bool other)
        {
            if(!_moneyInputs.TryGetValue(line.LineKey,out var input))return line;
            var codes=other?OtherCodes:BalanceCodes;
            return line with {Kind=input.Kind.SelectedIndex>=0?codes[input.Kind.SelectedIndex]:line.Kind,Party=input.Party.Text??"",Reference=input.Reference.Text??"",
                Amount=ParseDraftNumber(input.Amount),DueDate=input.Due.Date is {} due?DateOnly.FromDateTime(due):null,Note=input.Note.Text,Confirmed=input.Confirmed.IsChecked,
                AuxiliaryCode=ShopOpeningAuxiliaries.Find(line.AuxiliaryCode)?.Kind==(input.Kind.SelectedIndex>=0?codes[input.Kind.SelectedIndex]:line.Kind)?line.AuxiliaryCode:null};
        }
        decimal? equity=f.Equity;
        if(_equityInput is not null)
        {
            if(string.IsNullOrWhiteSpace(_equityInput.Text))equity=null;
            else if(!decimal.TryParse(_equityInput.Text,NumberStyles.Number,CultureInfo.InvariantCulture,out var parsed)||decimal.Round(parsed,4)!=parsed)
                throw new FormatException("净资产请输入数字，最多四位小数；资不抵债可填写负数。");
            else equity=parsed;
        }
        _draft=_draft with {Finance=f with {Funds=f.Funds.Select(l=>_fundInputs.TryGetValue(l.AccountId,out var input)
            ?l with {Amount=ParseDraftNumber(input.Amount),Confirmed=input.Confirmed.IsChecked}:l).ToArray(),
            Balances=f.Balances.Select(l=>Capture(l,false)).ToArray(),OtherItems=f.OtherItems.Select(l=>Capture(l,true)).ToArray(),Equity=equity}};
    }
    private void RenderOpeningFinanceReview(VerticalStackLayout content)
    {
        var f=BridgeDisplayFinance(_draft);if(f is null)return;
        decimal Sum(string kind)=>f.Balances.Concat(f.OtherItems).Where(l=>l.Kind==kind).Sum(l=>l.Amount??0);
        var stock=_draft.Lines.Sum(l=>(l.Quantity??0)*(l.UnitCost??0));
        var funds=f.Funds.Sum(l=>l.Amount??0);
        var ar=Sum("Receivable")+f.ExistingItems.Where(l=>l.Kind=="Receivable").Sum(l=>l.Amount);
        var ap=Sum("Payable")+f.ExistingItems.Where(l=>l.Kind=="Payable").Sum(l=>l.Amount);
        var assets=stock+funds+ar+Sum("AdvancePaid")+Sum("DepositPaid")+Sum("PrepaidExpense");
        var liabilities=ap+Sum("AdvanceReceived")+Sum("DepositReceived")+Sum("AccruedExpense");
        content.Children.Add(Text($"资金余额 {funds:N2} · 应收 {ar:N2} · 应付 {ap:N2}\n预付 {Sum("AdvancePaid"):N2} · 预收 {Sum("AdvanceReceived"):N2}\n押金及预付费用 {(Sum("DepositPaid")+Sum("PrepaidExpense")):N2} · 其他欠费／应退押金 {(Sum("AccruedExpense")+Sum("DepositReceived")):N2}\n资产合计 {assets:N2} · 负债合计 {liabilities:N2}\n应结转净资产 {assets-liabilities:N2}（须由店主自行核对）\n已结清历史费用 {Sum("SettledExpense"):N2}：只留说明，不重复入账。","OpeningFinanceTotals"));
        if(_draft.Bridge is not null)
        {
            content.Children.Add(Text($"已确认切点净资产 {f.Equity:N2}；后续投入未重复列入期初。修改草稿后需重新确认衔接。"));
            content.Children.Add(Action("重新核对存量衔接","OpeningBridgeReview",ShowOpeningBridgeAsync));
            return;
        }
        _equityInput=new Entry {Text=f.Equity?.ToString("0.####",CultureInfo.InvariantCulture),Keyboard=Keyboard.Numeric,Placeholder="店主核对后的净资产，可为负数",AutomationId="OpeningEquity"};
        var difference=Text($"核对差额 {(assets-liabilities-(f.Equity??0)):N2}","OpeningFinanceDifference");
        _equityInput.TextChanged+=(_,_)=>{FinanceChanged();difference.Text=decimal.TryParse(_equityInput.Text,out var value)?$"核对差额 {(assets-liabilities-value):N2}":"净资产待核对";};
        content.Children.Add(Field("启用前累计净资产（权益结转，不记为新收入）",_equityInput));content.Children.Add(difference);
        AddCheck(content,"已核对资产、负债及累计净资产；确认无重复、无遗漏","OpeningEquityConfirmed",f.EquityConfirmed,
            value=>_draft=_draft with {Finance=_draft.Finance with {EquityConfirmed=value}});
        if(_preview?.Finance is {} summary)content.Children.Add(Text($"后台核对：净资产 {summary.ExpectedEquity:N2} · 差额 {summary.Difference:N2}","OpeningFinanceVerified"));
    }
}
