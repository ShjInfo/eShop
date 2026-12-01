using eShop.Shop.API;

namespace eShop.ClientApp.Views;

public sealed partial class ShopFinanceVouchersView
{
    private void ConfigureVoucherQuery()
    {
        var month = (VerticalStackLayout)Filters.Children[0];
        Filters.Children.Clear();
        month.Children.Remove(MonthInput);
        month = AccountingField("会计期间", MonthInput);
        var status = AccountingField("凭证状态", _status);
        var source = AccountingField("来源类型", _source);
        _source.Placeholder="全部来源";
        _source.MaxLength = 50;
        _accountButton = Action("全部科目", "VoucherFilterAccount", async ct =>
        {
            if (CurrentOperationsShop is null || Role is null)
                return;
            var accounts = await Get<ShopAccountingAccount[]>(Root + "/accounts", ct);
            ct.ThrowIfCancellationRequested();
            var account = await ShowAccountPickerAsync(accounts, _queryAccount, ct, forQuery: true, clear: ClearQueryAccount,
                returnFocus: _accountButton);
            ct.ThrowIfCancellationRequested();
            if (account is not null)
            {
                _queryAccount = account;
                _accountButton.Text = $"{account.AccountCode} {account.Name}";
            }
        });
        QueryButton.VerticalOptions=LayoutOptions.End;
        QueryHelp.VerticalOptions=LayoutOptions.End;
        ToolTipProperties.SetText(QueryHelp,"会计凭证使用帮助");
        var reset = Action("重置", "VoucherQueryReset", async ct =>
        {
            ResetVoucherFilters();
            await RefreshAsync(ct);
        });
        var actions=new FlexLayout {Wrap=Microsoft.Maui.Layouts.FlexWrap.Wrap,Children={QueryButton,reset,QueryHelp}};
        var bar=new Grid {ColumnSpacing=12,RowSpacing=10,AutomationId="VoucherQueryBar"};
        var fields = new View[] { month, status, source, AccountingField("关键词", _keyword), AccountingField("科目", _accountButton),
            AccountingField("借方合计下限", _minimum), AccountingField("借方合计上限", _maximum) };
        foreach (var field in fields)
            bar.Children.Add(field);
        bar.Children.Add(actions);
        var previousColumns = 0;
        void Reflow()
        {
            var columns = bar.Width >= 760 ? 4 : bar.Width >= 360 ? 2 : 1;
            if (columns == previousColumns)
                return;
            previousColumns = columns;
            bar.ColumnDefinitions.Clear();
            bar.RowDefinitions.Clear();
            for (var i = 0; i < columns; i++)
                bar.ColumnDefinitions.Add(new(GridLength.Star));
            for (var i = 0; i < (fields.Length + columns - 1) / columns + 1; i++)
                bar.RowDefinitions.Add(new(GridLength.Auto));
            for (var i = 0; i < fields.Length; i++)
            {
                Grid.SetColumn(fields[i], i % columns);
                Grid.SetRow(fields[i], i / columns);
            }
            Grid.SetColumnSpan(actions, columns);
            Grid.SetRow(actions, bar.RowDefinitions.Count - 1);
        }
        bar.SizeChanged+=(_,_)=>Reflow();Reflow();
        Filters.Children.Add(bar);
    }

    private void ClearQueryAccount()
    {
        _queryAccount = null;
        if (_accountButton is not null)
            _accountButton.Text = "全部科目";
    }

    private void ResetVoucherFilters()
    {
        MonthInput.Text = DateTime.UtcNow.ToString("yyyy-MM", System.Globalization.CultureInfo.InvariantCulture);
        _source.Text = _keyword.Text = _minimum.Text = _maximum.Text = "";
        _status.SelectedIndex = 0;
        ClearQueryAccount();
        _appliedQuery = null;
    }

    private void RenderVoucherList(ShopVoucherPage result,ShopAccountingPeriod period)
    {
        var summary=new Grid {ColumnDefinitions=[new(GridLength.Star),new(GridLength.Auto)],Margin=new Thickness(0,10,0,4)};
        summary.Add(new Label { Text = PeriodLabel(period), FontSize = BusinessPageTypography.TableSize, FontAttributes = FontAttributes.Bold, VerticalOptions = LayoutOptions.Center });
        summary.Add(new Label { Text = $"共 {result.Total} 张凭证", FontSize = BusinessPageTypography.CaptionSize, VerticalOptions = LayoutOptions.Center }, 1);
        Rows.Children.Add(summary);
        if(result.Items.Length==0)
        {
            Rows.Children.Add(BusinessPageTypography.Body("没有符合条件的凭证"));
            return;
        }
        var selection = RenderVoucherSelection(result.Items, period);
        var wide=new VerticalStackLayout {Spacing=0};
        var heading=VoucherColumns();
        var titles=new[]{"选","凭证号","日期","来源","摘要","借方金额","贷方金额","状态",""};
        for(var i=0;i<titles.Length;i++)heading.Add(Cell(titles[i],bold:true,right:i is 5 or 6),i);
        var header=new Border {Content=heading,Padding=new Thickness(12,10),Stroke=Colors.Transparent};
        header.SetAppThemeColor(BackgroundColorProperty,Color.FromArgb("#EEF5F3"),Color.FromArgb("#263A35"));
        wide.Children.Add(header);
        var compact=new VerticalStackLayout {Spacing=8,IsVisible=false};
        foreach(var row in result.Items)
        {
            var grid=VoucherColumns();
            var values=new[]{row.VoucherNumber??"手工草稿",row.VoucherDate,VoucherSource(row.SourceType),
                string.IsNullOrWhiteSpace(row.Memo)?"—":row.Memo,row.TotalDebit.ToString("N4"),row.TotalCredit.ToString("N4"),SelectionBlocked(row) ?? VoucherStatus(row.Status)};
            grid.Add(selection(row), 0);
            for(var i=0;i<values.Length;i++)grid.Add(Cell(values[i],bold:i==0,right:i is 4 or 5),i+1);
            grid.Add(Action("查看","VoucherOpen",ct=>OpenVoucherAsync(row,ct)),8);
            var border=new Border {Content=grid,Padding=new Thickness(12,8),Stroke=Color.FromArgb("#DCE5E1"),StrokeThickness=0.5,
                AutomationId=$"VoucherRow{row.Id}"};
            wide.Children.Add(border);
            var text=new VerticalStackLayout {Spacing=6};
            var top=new Grid {ColumnDefinitions=[new(GridLength.Star),new(GridLength.Auto)]};
            top.Add(Cell(values[0],bold:true));top.Add(Cell(values[6]),1);text.Children.Add(top);
            text.Children.Add(Cell($"{values[1]} · {values[2]}"));text.Children.Add(Cell($"摘要：{values[3]}"));
            text.Children.Add(BusinessPageTypography.Body($"借 {values[4]}　贷 {values[5]}"));
            var choose = new Grid { ColumnDefinitions = [new(GridLength.Auto),new(GridLength.Star)] };
            choose.Add(selection(row));
            choose.Add(BusinessPageTypography.Body(SelectionBlocked(row) ?? "选择此手工草稿"),1);
            text.Children.Add(choose);
            text.Children.Add(Action("查看凭证","VoucherOpenCompact",ct=>OpenVoucherAsync(row,ct)));
            var card=new Border {Content=text,Padding=12,Stroke=Color.FromArgb("#DCE5E1"),AutomationId=$"VoucherCard{row.Id}"};
            compact.Children.Add(card);
        }
        wide.IsVisible = false;
        compact.IsVisible = true;
        var host=new Grid {AutomationId="VoucherList",Children={wide,compact}};
        host.SizeChanged+=(_,_)=>{var table=host.Width>=1000;wide.IsVisible=table;compact.IsVisible=!table;};
        Rows.Children.Add(host);
    }

    private static Grid VoucherColumns()=>new()
    {
        ColumnSpacing=10,
        ColumnDefinitions=[new(new GridLength(40)),new(new GridLength(145)),new(new GridLength(95)),new(new GridLength(90)),new(GridLength.Star),
            new(new GridLength(125)),new(new GridLength(125)),new(new GridLength(70)),new(new GridLength(64))]
    };

    private static Label Cell(string value,bool bold=false,bool right=false)
    {
        var label=new Label {Text=value,FontSize=BusinessPageTypography.TableSize,FontAttributes=bold?FontAttributes.Bold:FontAttributes.None,
            VerticalOptions=LayoutOptions.Center,HorizontalTextAlignment=right?TextAlignment.End:TextAlignment.Start,
            LineBreakMode=LineBreakMode.TailTruncation,MaxLines=1};
        ToolTipProperties.SetText(label,value);return label;
    }
}
