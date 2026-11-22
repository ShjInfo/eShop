using eShop.Shop.API;

namespace eShop.ClientApp.Views;

public sealed partial class ShopFinanceVouchersView
{
    private void ConfigureVoucherQuery()
    {
        var month=(View)Filters.Children[0];Filters.Children.Clear();
        var status=Field("凭证状态",_status);
        var source=Field("来源类型",_source);
        _source.Placeholder="全部来源";
        QueryButton.VerticalOptions=LayoutOptions.End;
        QueryHelp.VerticalOptions=LayoutOptions.End;
        ToolTipProperties.SetText(QueryHelp,"会计凭证使用帮助");
        var actions=new HorizontalStackLayout {Spacing=8,VerticalOptions=LayoutOptions.End,Children={QueryButton,QueryHelp}};
        var bar=new Grid {ColumnSpacing=12,RowSpacing=10,AutomationId="VoucherQueryBar"};
        bar.Children.Add(month);bar.Children.Add(status);bar.Children.Add(source);bar.Children.Add(actions);
        bool? narrow=null;
        void Reflow()
        {
            var compact=bar.Width>0&&bar.Width<760;
            if(narrow==compact)return;narrow=compact;
            bar.ColumnDefinitions.Clear();bar.RowDefinitions.Clear();
            if(compact)
            {
                bar.ColumnDefinitions.Add(new(GridLength.Star));bar.ColumnDefinitions.Add(new(GridLength.Star));
                for(var i=0;i<3;i++)bar.RowDefinitions.Add(new(GridLength.Auto));
                Place(month,0,0);Place(status,1,0);Place(source,0,1,2);Place(actions,0,2,2);
            }
            else
            {
                bar.ColumnDefinitions.Add(new(new GridLength(160)));bar.ColumnDefinitions.Add(new(new GridLength(160)));
                bar.ColumnDefinitions.Add(new(GridLength.Star));bar.ColumnDefinitions.Add(new(GridLength.Auto));
                bar.RowDefinitions.Add(new(GridLength.Auto));
                Place(month,0,0);Place(status,1,0);Place(source,2,0);Place(actions,3,0);
            }
        }
        static void Place(View view,int column,int row,int span=1)
        {Grid.SetColumn(view,column);Grid.SetRow(view,row);Grid.SetColumnSpan(view,span);}
        bar.SizeChanged+=(_,_)=>Reflow();Reflow();
        Filters.Children.Add(bar);
    }

    private void RenderVoucherList(ShopVoucherPage result,ShopAccountingPeriod period)
    {
        var summary=new Grid {ColumnDefinitions=[new(GridLength.Star),new(GridLength.Auto)],Margin=new Thickness(0,10,0,4)};
        summary.Add(new Label {Text=PeriodLabel(period),FontSize=13,FontAttributes=FontAttributes.Bold,VerticalOptions=LayoutOptions.Center});
        summary.Add(new Label {Text=$"共 {result.Total} 张凭证",FontSize=12,VerticalOptions=LayoutOptions.Center},1);
        Rows.Children.Add(summary);
        if(result.Items.Length==0)
        {
            Rows.Children.Add(new Label {Text="没有符合条件的凭证，可调整月份、状态或来源后查询。",Margin=new Thickness(12,24),FontSize=13});
            return;
        }
        var wide=new VerticalStackLayout {Spacing=0};
        var heading=VoucherColumns();
        var titles=new[]{"凭证号","日期","来源","摘要","借方金额","贷方金额","状态",""};
        for(var i=0;i<titles.Length;i++)heading.Add(Cell(titles[i],bold:true,right:i is 4 or 5),i);
        var header=new Border {Content=heading,Padding=new Thickness(12,10),Stroke=Colors.Transparent};
        header.SetAppThemeColor(BackgroundColorProperty,Color.FromArgb("#EEF5F3"),Color.FromArgb("#263A35"));
        wide.Children.Add(header);
        var compact=new VerticalStackLayout {Spacing=8,IsVisible=false};
        foreach(var row in result.Items)
        {
            var grid=VoucherColumns();
            var values=new[]{row.VoucherNumber??"手工草稿",row.VoucherDate,VoucherSource(row.SourceType),
                string.IsNullOrWhiteSpace(row.Memo)?"—":row.Memo,row.TotalDebit.ToString("N4"),row.TotalCredit.ToString("N4"),VoucherStatus(row.Status)};
            for(var i=0;i<values.Length;i++)grid.Add(Cell(values[i],bold:i==0,right:i is 4 or 5),i);
            grid.Add(Action("查看","VoucherOpen",ct=>OpenVoucherAsync(row,ct)),7);
            var border=new Border {Content=grid,Padding=new Thickness(12,8),Stroke=Color.FromArgb("#DCE5E1"),StrokeThickness=0.5,
                AutomationId=$"VoucherRow{row.Id}"};
            AddOpenGesture(border,row);wide.Children.Add(border);
            var text=new VerticalStackLayout {Spacing=6};
            var top=new Grid {ColumnDefinitions=[new(GridLength.Star),new(GridLength.Auto)]};
            top.Add(Cell(values[0],bold:true));top.Add(Cell(values[6]),1);text.Children.Add(top);
            text.Children.Add(Cell($"{values[1]} · {values[2]}"));text.Children.Add(Cell($"摘要：{values[3]}"));
            text.Children.Add(Cell($"借 {values[4]}　贷 {values[5]}"));
            text.Children.Add(Action("查看凭证","VoucherOpenCompact",ct=>OpenVoucherAsync(row,ct)));
            var card=new Border {Content=text,Padding=12,Stroke=Color.FromArgb("#DCE5E1"),AutomationId=$"VoucherCard{row.Id}"};
            AddOpenGesture(card,row);compact.Children.Add(card);
        }
        var host=new Grid {AutomationId="VoucherList",Children={wide,compact}};
        host.SizeChanged+=(_,_)=>{var table=host.Width>=1000;wide.IsVisible=table;compact.IsVisible=!table;};
        Rows.Children.Add(host);
    }

    private void AddOpenGesture(View view,ShopVoucherHeader row)
    {
        var tap=new TapGestureRecognizer();tap.Tapped+=async(_,_)=>await RunAsync(ct=>OpenVoucherAsync(row,ct));
        view.GestureRecognizers.Add(tap);
        SemanticProperties.SetDescription(view,$"打开凭证 {row.VoucherNumber??"手工草稿"}，{row.VoucherDate}，{VoucherStatus(row.Status)}");
    }

    private static Grid VoucherColumns()=>new()
    {
        ColumnSpacing=10,
        ColumnDefinitions=[new(new GridLength(155)),new(new GridLength(95)),new(new GridLength(95)),new(GridLength.Star),
            new(new GridLength(125)),new(new GridLength(125)),new(new GridLength(70)),new(new GridLength(64))]
    };

    private static Label Cell(string value,bool bold=false,bool right=false)
    {
        var label=new Label {Text=value,FontSize=13,FontAttributes=bold?FontAttributes.Bold:FontAttributes.None,
            VerticalOptions=LayoutOptions.Center,HorizontalTextAlignment=right?TextAlignment.End:TextAlignment.Start,
            LineBreakMode=LineBreakMode.TailTruncation,MaxLines=1};
        ToolTipProperties.SetText(label,value);return label;
    }
}
