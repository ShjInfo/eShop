using eShop.ClientApp.Models.Shops;
using eShop.ClientApp.Services.Identity;

namespace eShop.ClientApp.Views;

internal static class CustomerRoleEditorDialog
{
    internal static async Task<bool> ShowAsync(Page owner,PlatformCustomerRowViewModel row,CustomerContext customers)
    {
        var account=customers.Current.Scope;
        var completion=new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var body=new VerticalStackLayout {Padding=20,Spacing=12,MaximumWidthRequest=640};
        var message=BusinessPageTypography.Body("正在读取角色…");body.Add(message);
        var dialog=new ContentPage {Title="编辑客户角色",Content=new ScrollView {Content=body}};
        var saving=false;
        void Changed(){if(!customers.IsCurrent(account)){(owner.BindingContext as PlatformCustomerListViewModel)?.Stop();completion.TrySetResult(false);}}
        customers.Changed+=Changed;dialog.Disappearing+=(_,_)=>{if(!saving)completion.TrySetResult(false);};
        await owner.Navigation.PushModalAsync(dialog);
        PageContextHeader.Ensure(dialog,modal:true);
        try
        {
            var snapshot=await row.GetRoleEditorAsync();
            if(!customers.IsCurrent(account))return false;
            body.Clear();body.Add(BusinessPageTypography.Title($"编辑角色 · {row.Username}"));
            body.Add(BusinessPageTypography.Body("可同时具有多项角色。注册客户为基础身份，保留不变。保存后客户需重新登录。"));
            var choices=new Dictionary<string,CheckBox>(StringComparer.OrdinalIgnoreCase);
            foreach(var role in snapshot.Options)
            {
                var check=new CheckBox {IsChecked=snapshot.Roles.Contains(role,StringComparer.OrdinalIgnoreCase),IsEnabled=!snapshot.ReadOnly&&role!="Registered"};
                choices[role]=check;
                body.Add(new HorizontalStackLayout {Spacing=8,Children={check,BusinessPageTypography.Body(PlatformCustomerSummary.RoleCaption(role))}});
            }
            var captain=new Button {Text="设置该客户的小区团长任命",FontSize=14,IsEnabled=!snapshot.ReadOnly};
            body.Add(BusinessPageTypography.Body(row.Customer.Roles.Contains("CommunityCaptains")?"当前兼任小区团长。团长角色与负责小区一并设置。":"小区团长须同时指定负责小区，通过任命设置。"));
            body.Add(captain);
            var reason=new Editor {Placeholder="角色变更原因（必填，最多500字）",MaxLength=500,AutoSize=EditorAutoSizeOption.TextChanges,MinimumHeightRequest=80,IsEnabled=!snapshot.ReadOnly};body.Add(reason);
            message.Text=snapshot.ReadOnly?"系统内置管理员的角色不能修改。":"";body.Add(message);
            var save=new Button {Text="保存角色",FontSize=14,IsEnabled=!snapshot.ReadOnly};var cancel=new Button {Text="取消",FontSize=14};
            body.Add(new HorizontalStackLayout {Spacing=12,Children={save,cancel}});
            cancel.Clicked+=(_,_)=>completion.TrySetResult(false);
            captain.Clicked+=(_,_)=>completion.TrySetResult(true);
            save.Clicked+=async(_,_)=>
            {
                if(saving||!customers.IsCurrent(account))return;
                if(string.IsNullOrWhiteSpace(reason.Text)){message.Text="请填写角色变更原因。";return;}
                saving=true;save.IsEnabled=cancel.IsEnabled=captain.IsEnabled=false;
                foreach(var choice in choices.Values)choice.IsEnabled=false;reason.IsEnabled=false;
                try
                {
                    await row.SaveRolesAsync(new(choices.Where(x=>x.Value.IsChecked).Select(x=>x.Key).ToArray(),snapshot.Roles,reason.Text.Trim()));
                    completion.TrySetResult(false);
                }
                catch(Exception e){if(customers.IsCurrent(account))message.Text=e is HttpRequestException or TaskCanceledException?"保存结果尚未确认，请关闭后重新打开核实。":e.Message;}
                finally
                {
                    saving=false;save.IsEnabled=cancel.IsEnabled=captain.IsEnabled=true;reason.IsEnabled=true;
                    foreach(var choice in choices)choice.Value.IsEnabled=choice.Key!="Registered";
                }
            };
            return await completion.Task;
        }
        catch(Exception e){if(customers.IsCurrent(account)){message.Text=e.Message;body.Add(new Button {Text="关闭",Command=new Command(()=>completion.TrySetResult(false))});await completion.Task;}return false;}
        finally
        {
            customers.Changed-=Changed;
            if(owner.Navigation.ModalStack.Contains(dialog))await owner.Navigation.PopModalAsync();
        }
    }
}
