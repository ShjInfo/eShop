using System.Globalization;
using eShop.ClientApp.Services.Shops;
using eShop.Shop.API;
using ShopBusinessDay = eShop.Shop.API.ShopBusinessDay;

namespace eShop.ClientApp.Views;

// Uses the same opening snapshot and daily-report contracts as the web operations home.
public sealed class ShopBusinessHomeView : ShopFinancePage
{
    protected override bool RequiresFinanceRole => false;
    protected override bool CompactWorkspace => true;
    protected override bool StreamlinedQuery => true;
    protected override string NavigationSection => "shop-home";
    private readonly DatePicker _from = new() { AutomationId="BusinessHomeFrom", Format="yyyy-MM-dd" };
    private readonly DatePicker _to = new() { AutomationId="BusinessHomeTo", Format="yyyy-MM-dd" };
    private static DateTime Today => TimeZoneInfo.ConvertTimeBySystemTimeZoneId(DateTime.UtcNow,"Asia/Shanghai").Date;

    public ShopBusinessHomeView(ShopRegistrationService service, IShopService direct)
        : base(service,direct,"shop-home","经营首页",paginated:false)
    {
        _from.Date=new DateTime(Today.Year,Today.Month,1); _to.Date=Today;
    }

    protected override void OnAppearing()
    {
        if(Content is not AdminNavigationHost)ApplyQueryAttributes(new Dictionary<string,object>());
        base.OnAppearing();
    }

    protected override void ResetShop()
    {
        _from.Date=new DateTime(Today.Year,Today.Month,1);_to.Date=Today;
    }

    private static Label Body(string text)=>BusinessPageTypography.Body(text);
    private static string Amount(decimal? amount)=>amount is {} value?value.ToString("N2",CultureInfo.InvariantCulture)+" 元":"待核实";
    private Button Link(string text,string route)=>Action(text,null,async ct=>
    {
        var shop=CurrentOperationsShop;
        if(shop is null)return;
        await Shell.Current.GoToAsync($"{route}{(route.Contains('?')?'&':'?')}shopId={shop.Id}&direct={shop.Direct.ToString().ToLowerInvariant()}");
    });

    protected override async Task LoadPageAsync(int page,CancellationToken ct)
    {
        if(_from.Parent is Layout fromParent)fromParent.Children.Remove(_from);
        if(_to.Parent is Layout toParent)toParent.Children.Remove(_to);
        Editor.Children.Clear();Rows.Children.Clear();Filters.Children.Clear();
        var capability=await Get<ShopCapabilitiesDto>("/capabilities",ct);
        ct.ThrowIfCancellationRequested();
        // Backend authorizes each report; non-financial staff never request financial amounts.
        if(capability.Role is "Owner" or "Accountant" or "Viewer")
        {
            var openingArea=new VerticalStackLayout {Spacing=8};
            Editor.Children.Add(openingArea);
            openingArea.Children.Add(BusinessPageTypography.Section("财务期初"));
            try
            {
                var opening=await Get<ShopOpeningHome>("/accounting/opening-status",ct);
                ct.ThrowIfCancellationRequested();
                openingArea.Children.Add(Body(opening.State switch {"Applied"=>"已完成财务开账","Draft"=>"财务期初草稿待确认",_=>"财务期初待办理"}));
                if(opening.OpeningDate is {} date)openingArea.Children.Add(Body($"开账日期 {date:yyyy-MM-dd}"));
                if(opening.CurrentPeriod is {} period)openingArea.Children.Add(Body($"会计期间 {period.Year}-{period.Month:00}（{(period.Status==0?"开放":"已结账")}）"));
                var summary=new VerticalStackLayout {Spacing=6,IsVisible=opening.State!="Applied"};
                foreach(var (name,value) in new (string,decimal?)[]{("期初现金",opening.Cash),("期初银行",opening.Bank),("期初应收",opening.Receivables),("期初应付",opening.Payables),("期初库存金额",opening.Stock)})
                    summary.Children.Add(Body($"{name}：{Amount(value)}"));
                if(opening.State=="Applied")summary.Children.Add(Body($"开账期间库存账与交割金额差额：{Amount(opening.StockDifference)}"));
                summary.Children.Add(Body(opening.CurrentPeriod is null?"会计期间尚未建立，借贷余额待核验。":$"当前期间期初借方 {Amount(opening.Debit)}，贷方 {Amount(opening.Credit)}，差额 {Amount(opening.Debit-opening.Credit)}。"));
                if(opening.State=="Applied")
                {
                    var toggle=new Button {Text="查看财务期初摘要",FontSize=14};
                    toggle.Clicked+=(_,_)=>{summary.IsVisible=!summary.IsVisible;toggle.Text=summary.IsVisible?"收起财务期初摘要":"查看财务期初摘要";};
                    openingArea.Children.Add(toggle);
                }
                openingArea.Children.Add(summary);
                if(opening.State!="Applied")foreach(var pending in opening.Pending)openingArea.Children.Add(Body(pending));
                if(capability.Role=="Owner")openingArea.Children.Add(Link(opening.State=="Applied"?"查看开账记录":"继续办理开账",opening.State=="Applied"?"ShopOpeningRecords":"ShopInventoryOpening"));
                openingArea.Children.Add(Link("核算报表：期初、本期发生与期末余额","ShopFinanceReports?section=shop-finance-reports"));
            }
            catch(Exception) when(!ct.IsCancellationRequested)
            {openingArea.Children.Add(Body("财务期初状态暂时无法核验，请刷新后重试。"));}

            Rows.Children.Add(BusinessPageTypography.Section("经营概览"));
            var query=new HorizontalStackLayout {Spacing=8};
            query.Children.Add(Field("开始日期",_from));query.Children.Add(Field("结束日期",_to));
            query.Children.Add(Action("查询 / 刷新","BusinessHomeRefresh",token=>LoadPageAsync(0,token)));
            Rows.Children.Add(new ScrollView {Orientation=ScrollOrientation.Horizontal,Content=query});
            var presets=new HorizontalStackLayout {Spacing=8};
            foreach(var name in new[]{"今日","昨日","本周","本月"})presets.Children.Add(Action(name,null,async token=>
            {
                var end=Today;var start=name switch {"昨日"=>end.AddDays(-1),"本周"=>end.AddDays(-(((int)end.DayOfWeek+6)%7)),"本月"=>new DateTime(end.Year,end.Month,1),_=>end};
                _from.Date=start;_to.Date=name=="昨日"?start:end;
                await LoadPageAsync(0,token);
            }));
            Rows.Children.Add(new ScrollView {Orientation=ScrollOrientation.Horizontal,Content=presets});
            Rows.Children.Add(Body("人民币，北京时间，按发货和退货确认。销售净额已扣退货，成本沿用原出库成本。订单数每日去重。"));
            var from=_from.Date??Today;var to=_to.Date??Today;
            if(from>to||(to-from).Days>365||from.Year<2000||to.Year>9998)
                Rows.Children.Add(Body("请选择不超过366天的有效日期范围。"));
            else try
            {
                var days=await Get<ShopBusinessDay[]>($"/reports/gross-profit/daily?from={from:yyyy-MM-dd}&to={to:yyyy-MM-dd}",ct);
                ct.ThrowIfCancellationRequested();
                var complete=days.All(x=>x.MissingCostEvents==0);
                Rows.Children.Add(Body($"销售额 {Amount(days.Sum(x=>x.Sales))} · 退货额 {Amount(days.Sum(x=>x.Returns))} · 销售净额 {Amount(days.Sum(x=>x.NetRevenue))} · 销售成本 {Amount(complete?days.Sum(x=>x.NetCost??0):null)} · 净毛利 {Amount(complete?days.Sum(x=>x.GrossProfit??0):null)}"));
                if(!complete)Rows.Children.Add(Body("存在缺失成本记录，净毛利尚未完整确认。"));
                var table=new Grid {ColumnSpacing=16,RowSpacing=8};
                for(var col=0;col<8;col++)table.ColumnDefinitions.Add(new ColumnDefinition(GridLength.Auto));
                void Row(string[] cells,bool header=false)
                {
                    var row=table.RowDefinitions.Count;table.RowDefinitions.Add(new RowDefinition(GridLength.Auto));
                    for(var col=0;col<cells.Length;col++)table.Add(new Label {Text=cells[col],FontSize=BusinessPageTypography.TableSize,FontAttributes=header?FontAttributes.Bold:FontAttributes.None,HorizontalTextAlignment=col==0?TextAlignment.Start:TextAlignment.End},col,row);
                }
                Row(["日期","订单数","销售额","退货额","销售净额","销售成本","净毛利","毛利率"],true);
                foreach(var day in days)Row([day.Day.ToString("yyyy-MM-dd"),day.OrderCount.ToString(),Amount(day.Sales),Amount(day.Returns),Amount(day.NetRevenue),Amount(day.NetCost),Amount(day.GrossProfit),day.GrossProfit is {} profit&&day.NetRevenue>0?(profit/day.NetRevenue).ToString("P1",CultureInfo.InvariantCulture):"—"]);
                Rows.Children.Add(new ScrollView {Orientation=ScrollOrientation.Horizontal,Content=table});
                if(days.All(x=>x.OrderCount==0))Rows.Children.Add(Body("所选日期暂无已确认的销售和退货。"));
            }
            catch(Exception) when(!ct.IsCancellationRequested)
            {Rows.Children.Add(Body("经营日报暂时无法读取，请刷新或打开毛利明细。"));}
            Rows.Children.Add(Link("毛利明细","ShopFinanceAnalysis"));
            Rows.Children.Add(Link("资金收支","ShopFinanceCashflow"));
        }
        if(capability.Role is "Owner" or "Warehouse" or "Purchaser")
        {
            Rows.Children.Add(BusinessPageTypography.Section("本店待办与库存"));
            if(capability.Role is "Owner" or "Warehouse")Rows.Children.Add(Link("订单与待发货","ShopOperationsWorkspace?section=shop-orders"));
            Rows.Children.Add(Link("采购与待收货","ShopPurchasingWorkspace?section=shop-purchases"));
            Rows.Children.Add(Link("库存报表（低库存、临期）","ShopPurchasingWorkspace?section=shop-inventory-reports"));
        }
        Rows.Children.Add(Body("从经营菜单进入商品、订单、收银、进销存和财务。打开具体业务后，菜单会标明当前位置。"));
    }
}
