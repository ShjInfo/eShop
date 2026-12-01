namespace eShop.ClientApp.Views;

public sealed partial class ShopInventoryOpeningView
{
    // Keep the two financial steps independent, and reset both on shop/account changes.
    private readonly int[] _moneyPages=[0,0];
    private readonly int[] _moneyPageSizes=[10,10];
    private View _moneyPageAnchor;

    private int MoneyPageCount(bool other)
    {
        var count=(other?_draft.Finance.OtherItems:_draft.Finance.Balances).Count;
        return Math.Max(1,(count+_moneyPageSizes[other?1:0]-1)/_moneyPageSizes[other?1:0]);
    }
    private void ShowMoneyLinePage(bool other,Guid key)
    {
        var lines=other?_draft.Finance.OtherItems:_draft.Finance.Balances;
        var index=lines.ToList().FindIndex(l=>l.LineKey==key);
        if(index>=0)_moneyPages[other?1:0]=index/_moneyPageSizes[other?1:0];
    }
    private View MoneyPager(bool other,string position)
    {
        var index=other?1:0;var page=_moneyPages[index];var size=_moneyPageSizes[index];
        var count=(other?_draft.Finance.OtherItems:_draft.Finance.Balances).Count;
        var prefix=other?"OpeningOther":"OpeningBalance";
        var panel=new VerticalStackLayout {Spacing=6,AutomationId=$"{prefix}Pager{position}"};
        panel.Children.Add(Text($"共 {count} 项 · 第 {page+1} / {MoneyPageCount(other)} 页 · 显示 {(count==0?0:page*size+1)}–{Math.Min(count,(page+1)*size)} 项",$"{prefix}PageSummary{position}"));
        var buttons=new FlexLayout {Wrap=Microsoft.Maui.Layouts.FlexWrap.Wrap};
        void Add(string label,string id,int target,bool enabled)
        {
            var button=Action(label,$"{prefix}{id}{position}",ct=>ChangeMoneyPageAsync(other,target,size,ct));
            button.IsEnabled=enabled;button.Margin=new Thickness(0,0,6,6);buttons.Children.Add(button);
        }
        Add("首页","First",0,page>0);Add("上一页","Previous",page-1,page>0);
        Add("下一页","Next",page+1,page<MoneyPageCount(other)-1);Add("末页","Last",MoneyPageCount(other)-1,page<MoneyPageCount(other)-1);
        panel.Children.Add(buttons);
        if(position=="Top")
        {
            var sizes=new[]{1,5,10,20,50};
            var picker=new Picker {Title="每页数量",WidthRequest=150,HorizontalOptions=LayoutOptions.Start,AutomationId=$"{prefix}PageSize"};
            foreach(var option in sizes)picker.Items.Add($"每页 {option} 项");
            picker.SelectedIndex=Array.IndexOf(sizes,size);
            picker.SelectedIndexChanged+=async(_,_)=>
            {
                if(picker.SelectedIndex<0)return;
                var nextSize=sizes[picker.SelectedIndex];
                await RunAsync(ct=>ChangeMoneyPageAsync(other,page*size/nextSize,nextSize,ct));
            };
            panel.Children.Add(picker);
        }
        return panel;
    }
    private async Task ChangeMoneyPageAsync(bool other,int page,int size,CancellationToken ct)
    {
        CaptureDraft();
        _moneyPages[other?1:0]=page;_moneyPageSizes[other?1:0]=size;
        RenderWizard();
        await ScrollToMeasuredContentAsync(_moneyPageAnchor,ct);
    }

}
