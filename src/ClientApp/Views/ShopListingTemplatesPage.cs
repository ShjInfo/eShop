using System.Globalization;
using eShop.ClientApp.Services.Shops;
using eShop.StoreCommerce;

namespace eShop.ClientApp.Views;

internal sealed class ShopListingTemplatesPage : ContentPageBase
{
    private readonly int shopId;
    private readonly ShopRegistrationService shop;
    private readonly Picker categoryPicker=new(){Title="请选择商品类目",FontSize=BusinessPageTypography.BodySize};
    private readonly Entry title=new(){MaxLength=120,FontSize=BusinessPageTypography.BodySize};
    private readonly Label status=BusinessPageTypography.Body("");
    private readonly VerticalStackLayout editor=new(){Spacing=8};
    private readonly VerticalStackLayout drafts=new(){Spacing=6};
    private readonly VerticalStackLayout actions=new(){Spacing=12,Padding=16,MaximumWidthRequest=750};
    private readonly Dictionary<string,Func<string>> inputs=new(StringComparer.Ordinal);
    private ListingEditTemplate[] templates=[];
    private ListingEditTemplate? current;
    private Guid draftId;
    private long revision;
    private string storedTitle="";
    private Dictionary<string,string> storedFields=new(StringComparer.Ordinal);
    private bool loaded;
    private bool busy;
    private CancellationTokenSource? appearance;

    public ShopListingTemplatesPage(int shopId,ShopRegistrationService shop)
    {
        this.shopId=shopId;
        this.shop=shop;
        Title="类目上架模板";
        BusinessPageTypography.ApplyPageTitle(this);
        PageContextHeader.SetOperationsShop(this,shopId);
        SemanticProperties.SetDescription(categoryPicker,"商品类目");
        actions.Children.Add(status);
        actions.Children.Add(BusinessPageTypography.Section("商品类目"));
        actions.Children.Add(categoryPicker);
        actions.Children.Add(Action("选用模板",ChooseTemplateAsync));
        actions.Children.Add(editor);
        actions.Children.Add(BusinessPageTypography.Section("本店上架草稿"));
        actions.Children.Add(drafts);
        Content=new ScrollView{Content=actions};
    }

    protected override async void OnAppearing()
    {
        base.OnAppearing();
        appearance=new();
        if(!loaded)await RunAsync(async ct=>
        {
            templates=await shop.GetListingTemplatesAsync(shopId,ct);
            ct.ThrowIfCancellationRequested();
            categoryPicker.ItemsSource=templates.Select(t=>$"{t.Group} · {t.Name}").ToArray();
            await LoadDraftsAsync(1,ct);
            loaded=true;
        });
    }

    protected override void OnDisappearing()
    {
        appearance?.Cancel();
        appearance?.Dispose();
        appearance=null;
        base.OnDisappearing();
    }

    private async Task ChooseTemplateAsync(CancellationToken ct)
    {
        if(categoryPicker.SelectedIndex<0){status.Text="请先选择商品类目。";return;}
        if(!await MayReplaceAsync())return;
        ct.ThrowIfCancellationRequested();
        ShowEditor(templates[categoryPicker.SelectedIndex],null);
    }

    private async Task OpenDraftAsync(Guid key,CancellationToken ct)
    {
        if(!await MayReplaceAsync())return;
        var draft=await shop.GetListingDraftAsync(shopId,key,ct);
        ct.ThrowIfCancellationRequested();
        var template=templates.Single(t=>t.Code==draft.TemplateCode);
        categoryPicker.SelectedIndex=Array.IndexOf(templates,template);
        ShowEditor(template,draft);
    }

    private Task<bool> MayReplaceAsync()
    {
        var changed=current is not null && (title.Text!=storedTitle ||
            inputs.Any(e=>e.Value()!=storedFields.GetValueOrDefault(e.Key,"")));
        return changed?DisplayAlertAsync("草稿尚未保存","要放弃当前表单的修改吗？","放弃修改","继续编辑"):Task.FromResult(true);
    }

    private void ShowEditor(ListingEditTemplate template,ListingEditDraft? draft)
    {
        current=template;
        draftId=draft?.DraftKey??Guid.NewGuid();
        revision=draft?.Revision??0;
        title.Text=storedTitle=draft?.Title??"";
        title.Placeholder=template.Example;
        SemanticProperties.SetDescription(title,"上架名称");
        storedFields=draft?.Fields??new(StringComparer.Ordinal);
        inputs.Clear();
        editor.Children.Clear();
        editor.Children.Add(BusinessPageTypography.Section(template.Name));
        editor.Children.Add(BusinessPageTypography.Body(template.Mode));
        editor.Children.Add(new Label{Text=template.Rule,FontSize=BusinessPageTypography.CaptionSize});
        editor.Children.Add(BusinessPageTypography.Body("上架名称"));
        editor.Children.Add(title);
        foreach(var field in template.Fields)
        {
            editor.Children.Add(BusinessPageTypography.Body(field.Label+(field.Required?"":"（按需）")));
            var value=storedFields.GetValueOrDefault(field.Key,"");
            var (view,read)=MakeInput(field,value);
            SemanticProperties.SetDescription(view,field.Label);
            inputs.Add(field.Key,read);
            editor.Children.Add(view);
        }
        editor.Children.Add(Action("保存草稿",SaveAsync));
        status.Text=draft is {MissingFields.Length:>0}?"待补 "+string.Join("、",draft.MissingFields):"";
    }

    private static (View,Func<string>) MakeInput(ListingEditField field,string value)
    {
        if(field.Kind=="choice")
        {
            var picker=new Picker{Title="请选择",ItemsSource=field.Options,SelectedItem=value,FontSize=BusinessPageTypography.BodySize};
            return (picker,()=>picker.SelectedItem?.ToString()??"");
        }
        if(field.Kind=="text")
        {
            var editor=new Editor{Text=value,MaxLength=800,AutoSize=EditorAutoSizeOption.TextChanges,FontSize=BusinessPageTypography.BodySize};
            return (editor,()=>editor.Text??"");
        }
        var entry=new Entry{Text=value,MaxLength=field.Kind=="date"?10:18,Placeholder=field.Kind=="date"?"年-月-日，例如 2026-12-03":null,
            Keyboard=field.Kind=="date"?Keyboard.Default:Keyboard.Numeric,FontSize=BusinessPageTypography.BodySize};
        return (entry,()=>field.Kind=="money"&&decimal.TryParse(entry.Text,NumberStyles.AllowDecimalPoint,CultureInfo.CurrentCulture,out var amount)
            ?amount.ToString(CultureInfo.InvariantCulture):entry.Text??"");
    }

    private async Task SaveAsync(CancellationToken ct)
    {
        if(current is null)return;
        var values=inputs.ToDictionary(e=>e.Key,e=>e.Value(),StringComparer.Ordinal);
        var result=await shop.SaveListingDraftAsync(shopId,draftId,new(current.Code,current.Version,title.Text??"",values,revision),ct);
        ct.ThrowIfCancellationRequested();
        ShowEditor(current,result);
        status.Text=result.MissingFields.Length>0?"草稿已保存，待补 "+string.Join("、",result.MissingFields):"本店草稿已保存。";
        await LoadDraftsAsync(1,ct);
    }

    private async Task LoadDraftsAsync(int page,CancellationToken ct)
    {
        var result=await shop.GetListingDraftsAsync(shopId,page,ct);
        ct.ThrowIfCancellationRequested();
        drafts.Children.Clear();
        if(result.Items.Length==0)drafts.Children.Add(BusinessPageTypography.Body("本页暂无草稿。"));
        foreach(var draft in result.Items)
        {
            var name=templates.FirstOrDefault(t=>t.Code==draft.TemplateCode)?.Name??draft.TemplateCode;
            drafts.Children.Add(Action($"{draft.Title} · {name}",token=>OpenDraftAsync(draft.DraftKey,token)));
        }
        if(result.Page>1)drafts.Children.Add(Action("上一页",token=>LoadDraftsAsync(result.Page-1,token)));
        if(result.HasMore)drafts.Children.Add(Action("下一页",token=>LoadDraftsAsync(result.Page+1,token)));
    }

    private Button Action(string text,Func<CancellationToken,Task> run)
    {
        var button=new Button{Text=text,FontSize=BusinessPageTypography.BodySize,HorizontalOptions=LayoutOptions.Start};
        button.Clicked+=async(_,_)=>await RunAsync(run);
        return button;
    }

    private async Task RunAsync(Func<CancellationToken,Task> run)
    {
        if(busy||appearance is null)return;
        busy=true;
        var ct=appearance.Token;
        try{await run(ct);}
        catch(OperationCanceledException)when(ct.IsCancellationRequested){}
        catch(InvalidOperationException e){if(!ct.IsCancellationRequested)status.Text=e.Message;}
        catch(Exception e)when(e is HttpRequestException or System.Text.Json.JsonException or TaskCanceledException)
        {if(!ct.IsCancellationRequested)status.Text="暂时无法完成，请重新进入核对本店草稿。";}
        finally{busy=false;}
    }
}
