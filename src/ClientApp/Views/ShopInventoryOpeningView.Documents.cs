using eShop.Shop.API;

namespace eShop.ClientApp.Views;

public sealed partial class ShopInventoryOpeningView
{
    private string[] _partyNames=[];
    private static string AuxiliaryCaption(ShopOpeningMoneyLine line)=>ShopOpeningAuxiliaries.Find(line.AuxiliaryCode) is {} a
        ?$"{a.Category} · {a.Code} {a.Name}":"选择常用辅助科目（可选）";

    private View PartyCompletion(Entry entry)
    {
        var matches=new VerticalStackLayout {Spacing=2,IsVisible=false};
        var choosing=false;
        void Refresh()
        {
            matches.Children.Clear();
            if(choosing){matches.IsVisible=false;return;}
            var finance=_draft.Finance;
            var source=_partyNames.Concat(finance.ExistingItems.Select(x=>x.Party))
                .Concat(finance.Balances.Concat(finance.OtherItems).Select(x=>x.Party));
            foreach(var name in ShopOpeningAuxiliaries.MatchParties(source,entry.Text))
            {
                if(name==entry.Text)continue;
                var option=new Button {Text=name,FontSize=13,HorizontalOptions=LayoutOptions.Fill,Padding=8,MinimumHeightRequest=36};
                option.Clicked+=(_,_)=>{choosing=true;entry.Text=name;entry.Unfocus();choosing=false;matches.IsVisible=false;};
                matches.Children.Add(option);
            }
            matches.IsVisible=entry.IsFocused&&matches.Children.Count>0;
        }
        entry.TextChanged+=(_,_)=>Refresh();entry.Focused+=(_,_)=>Refresh();
        // Do not hide on Unfocused: the suggestion button must receive the tap first.
        return new VerticalStackLayout {Spacing=2,Children={entry,matches}};
    }

    private void UpdateMoneyLine(Guid key,bool other,Func<ShopOpeningMoneyLine,ShopOpeningMoneyLine> update)
    {
        var finance=_draft.Finance;
        _draft=_draft with {Finance=other
            ?finance with {OtherItems=finance.OtherItems.Select(l=>l.LineKey==key?update(l):l).ToArray(),OtherConfirmed=false,EquityConfirmed=false}
            :finance with {Balances=finance.Balances.Select(l=>l.LineKey==key?update(l):l).ToArray(),BalancesConfirmed=false,EquityConfirmed=false}};
        DraftChanged();RenderWizard();
    }

    private Task ShowAuxiliaryPickerAsync(bool other,Guid? lineKey,CancellationToken ct)
    {
        CaptureDraft();
        var scope=CurrentOperationsShop;
        var rows=new VerticalStackLayout {Spacing=8};
        var search=new SearchBar {Placeholder="按分类、名称或建议代码查找",AutomationId="OpeningAuxiliarySearch"};
        OpeningDialog dialog=null;
        void Choose(ShopOpeningAuxiliary? item)
        {
            dialog.Close();
            if(ct.IsCancellationRequested||CurrentOperationsShop!=scope)return;
            if(lineKey is {} key)UpdateMoneyLine(key,other,l=>l with {Kind=item?.Kind??l.Kind,AuxiliaryCode=item?.Code,Confirmed=false});
            else if(item is not null)
            {
                var f=_draft.Finance;
                var line=new ShopOpeningMoneyLine(Guid.NewGuid(),item.Kind,"","",null,AuxiliaryCode:item.Code);
                _draft=_draft with {Finance=other?f with {OtherItems=f.OtherItems.Append(line).ToArray(),OtherConfirmed=false,NoOther=false,EquityConfirmed=false}
                    :f with {Balances=f.Balances.Append(line).ToArray(),BalancesConfirmed=false,NoBalances=false,EquityConfirmed=false}};
                ShowMoneyLinePage(other,line.LineKey);DraftChanged();RenderWizard();
            }
        }
        void Render()
        {
            rows.Children.Clear();
            if(lineKey.HasValue){var clear=new Button {Text="不使用建议科目，手工填写"};clear.Clicked+=(_,_)=>Choose(null);rows.Children.Add(clear);}
            var query=search.Text?.Trim()??"";
            var options=ShopOpeningAuxiliaries.All.Where(x=>ShopOpeningAuxiliaries.IsBalance(x.Kind)!=other
                &&$"{x.Category} {x.Name} {x.Code} {x.AccountCode}".Contains(query,StringComparison.OrdinalIgnoreCase)).ToArray();
            foreach(var group in options.GroupBy(x=>x.Category))
            {
                rows.Children.Add(new Label {Text=group.Key,FontAttributes=FontAttributes.Bold,Margin=new Thickness(0,8,0,0)});
                foreach(var item in group)
                {
                    var button=new Button {Text=$"{item.Code}  {item.Name}\n{(item.AccountCode.Length==0?"只留历史说明，不入账":"本系统记账科目 "+item.AccountCode)}",FontSize=14,HorizontalOptions=LayoutOptions.Fill,MinimumHeightRequest=56};
                    button.Clicked+=(_,_)=>Choose(item);rows.Children.Add(button);
                }
            }
            if(options.Length==0)rows.Children.Add(new Label {Text="没有匹配项，可换个词搜索或返回手工填写。"});
        }
        var close=new Button {Text="关闭",HorizontalOptions=LayoutOptions.End};close.Clicked+=(_,_)=>dialog.Close();
        var grid=new Grid {Padding=18,RowDefinitions=[new(GridLength.Auto),new(GridLength.Auto),new(GridLength.Auto),new(GridLength.Star)],RowSpacing=10};
        grid.Add(close);grid.Add(new Label {Text="常用辅助明细为平台建议，可选用或手工填写；不会覆盖本店已有科目。代码不是统一法定的辅助科目编码。已结清费用只留说明。",LineBreakMode=LineBreakMode.WordWrap},0,1);
        grid.Add(search,0,2);grid.Add(new ScrollView {Content=rows},0,3);
        search.TextChanged+=(_,_)=>Render();Render();dialog=new OpeningDialog(PageSurface,grid,ct);return Task.CompletedTask;
    }

    private View PhotoActions(ShopOpeningMoneyLine line,bool other)
    {
        var row=new HorizontalStackLayout {Spacing=4};
        row.Children.Add(Action("相册",$"OpeningPhotoPick{line.LineKey:N}",ct=>AddDocumentPhotoAsync(line.LineKey,other,false,ct)));
        if(MediaPicker.Default.IsCaptureSupported)row.Children.Add(Action("拍照",$"OpeningPhotoCapture{line.LineKey:N}",ct=>AddDocumentPhotoAsync(line.LineKey,other,true,ct)));
        return row;
    }

    private async Task AddDocumentPhotoAsync(Guid key,bool other,bool camera,CancellationToken ct)
    {
        CaptureDraft();var scope=CurrentOperationsShop;
        var line=(other?_draft.Finance.OtherItems:_draft.Finance.Balances).Single(l=>l.LineKey==key);
        if(line.Photos?.Count>=3){Message("每项原单据最多保留3张照片。");return;}
        var options=new MediaPickerOptions {Title="原单据照片",MaximumWidth=1600,MaximumHeight=1600,CompressionQuality=85,PreserveMetaData=false,RotateImage=true,SelectionLimit=1};
        var file=camera?await MediaPicker.Default.CapturePhotoAsync(options):(await MediaPicker.Default.PickPhotosAsync(options)).FirstOrDefault();
        if(file is null)return;
        await using var input=await file.OpenReadAsync();using var output=new MemoryStream();
        var buffer=new byte[81920];int read;
        while((read=await input.ReadAsync(buffer,ct))>0)
        {
            if(output.Length+read>ShopOpeningAuxiliaries.MaxPhotoBytes){Message("照片超过2 MB，请裁剪或压缩后重选。");return;}
            await output.WriteAsync(buffer.AsMemory(0,read),ct);
        }
        ct.ThrowIfCancellationRequested();if(CurrentOperationsShop!=scope)return;
        var data=output.ToArray();
        var mime=data.Length>=8&&data.AsSpan(0,8).SequenceEqual(new byte[]{137,80,78,71,13,10,26,10})?"image/png"
            :data.Length>=3&&data[0]==255&&data[1]==216&&data[2]==255?"image/jpeg":null;
        if(mime is null){Message("仅支持JPEG或PNG照片，请重新选择。");return;}
        var total=_draft.Finance.Balances.Concat(_draft.Finance.OtherItems).Sum(l=>(l.Photos??[]).Sum(p=>(long)p.Data.Length));
        if(total+data.Length>ShopOpeningAuxiliaries.MaxDraftPhotoBytes){Message("本份草稿照片合计最多8 MB。");return;}
        var id=Guid.NewGuid();var photo=new ShopOpeningDocumentPhoto(id,$"原单据-{id:N}.{(mime=="image/png"?"png":"jpg")}",mime,data);
        UpdateMoneyLine(key,other,l=>l with {Photos=(l.Photos??[]).Append(photo).ToArray(),Confirmed=false});
        Message("原单据照片已加入草稿；点击保存草稿后存入本店数据库，未改变营业账目。");
    }

    private void AddPhotoPreviews(VerticalStackLayout row,ShopOpeningMoneyLine line,bool other)
    {
        foreach(var photo in line.Photos??[])
        {
            var image=new Image {Source=ImageSource.FromStream(()=>new MemoryStream(photo.Data,false)),HeightRequest=90,WidthRequest=120,Aspect=Aspect.AspectFit};
            var actions=new HorizontalStackLayout {Spacing=8,Children={image,
                Action("查看原单据",$"OpeningPhotoView{photo.Id:N}",ct=>OpeningPhotoViewer.ShowAsync(PageSurface,photo,ct)),
                Action("从草稿移除",$"OpeningPhotoRemove{photo.Id:N}",async ct=>{
                    if(!await DisplayAlertAsync("移除照片","仅从当前草稿移除，已保存的历史版本不会被删除。","移除","保留"))return;
                    CaptureDraft();UpdateMoneyLine(line.LineKey,other,l=>l with {Photos=(l.Photos??[]).Where(p=>p.Id!=photo.Id).ToArray(),Confirmed=false});})}};
            row.Children.Add(actions);
        }
    }
}

internal sealed class OpeningDialog : ContentView
{
    private readonly Grid _surface;
    private readonly Border _panel;
    private CancellationTokenRegistration _registration;
    internal OpeningDialog(Grid surface,View content,CancellationToken ct=default)
    {
        _surface=surface;ZIndex=20;BackgroundColor=Color.FromArgb("#77000000");
        _panel=new Border {Content=content,BackgroundColor=Colors.White,Padding=8,StrokeShape=new Microsoft.Maui.Controls.Shapes.RoundRectangle {CornerRadius=14},HorizontalOptions=LayoutOptions.Center,VerticalOptions=LayoutOptions.Center};
        Content=new Grid {Children={_panel}};surface.Children.Add(this);
        _registration=ct.Register(()=>MainThread.BeginInvokeOnMainThread(Close));
    }
    internal void Close(){_registration.Dispose();_surface.Children.Remove(this);}
    protected override void OnSizeAllocated(double width,double height)
    {
        base.OnSizeAllocated(width,height);
        if(width>32&&height>32){_panel.WidthRequest=Math.Min(760,width-32);_panel.HeightRequest=Math.Min(680,height-32);}
    }
}

internal static class OpeningPhotoViewer
{
    internal static Task ShowAsync(Grid surface,ShopOpeningDocumentPhoto photo,CancellationToken ct)
    {
        OpeningDialog dialog=null;
        var close=new Button {Text="关闭照片",HorizontalOptions=LayoutOptions.End};close.Clicked+=(_,_)=>dialog.Close();
        var grid=new Grid {Padding=16,RowDefinitions=[new(GridLength.Auto),new(GridLength.Star)],RowSpacing=8};
        grid.Add(close);grid.Add(new Image {Source=ImageSource.FromStream(()=>new MemoryStream(photo.Data,false)),Aspect=Aspect.AspectFit},0,1);
        dialog=new OpeningDialog(surface,grid,ct);return Task.CompletedTask;
    }
}
