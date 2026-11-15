using eShop.ClientApp.Models.Shops;

namespace eShop.ClientApp.Views;

public static class PasswordResetAuthorizationDialog
{
    public static async Task<CustomerPasswordResetAuthorization> ShowAsync(Page owner,string username)
    {
        var completion=new TaskCompletionSource<CustomerPasswordResetAuthorization>(TaskCreationOptions.RunContinuationsAsynchronously);
        var password=new Entry{Placeholder="输入当前管理员密码",IsPassword=true,IsTextPredictionEnabled=false,MaxLength=1024};
        var reason=new Editor{Placeholder="复位原因（必填）",MaxLength=2000,HeightRequest=100};
        var error=new Label{TextColor=Colors.Red};
        var confirm=new Button{Text="确认复位"};var cancel=new Button{Text="取消"};
        var dialog=new ContentPage{Title="客户密码复位",Content=new ScrollView{Content=new VerticalStackLayout
        {
            Padding=24,Spacing=16,MaximumWidthRequest=480,VerticalOptions=LayoutOptions.Center,
            Children={new Label{Text=$"为客户“{username}”复位密码",FontSize=20},
                new Label{Text="请先核实客户身份，并填写复位原因。原因将与操作人、客户和操作时间一并留档。确认后将立即退出该客户的全部登录设备，原密码不能继续登录。复位码仅显示本次，请通过核实过的渠道交付。"},
                reason,password,error,confirm,cancel}
        }}};
        confirm.Clicked+=(_,_)=>
        {
            if(string.IsNullOrWhiteSpace(password.Text)||string.IsNullOrWhiteSpace(reason.Text)){error.Text="请填写复位原因和管理员密码。";return;}
            completion.TrySetResult(new(password.Text,reason.Text.Trim()));
        };
        cancel.Clicked+=(_,_)=>completion.TrySetResult(null);
        dialog.Disappearing+=(_,_)=>completion.TrySetResult(null);
        await owner.Navigation.PushModalAsync(dialog);
        try{return await completion.Task;}
        finally
        {
            password.Text="";
            if(owner.Navigation.ModalStack.Contains(dialog))await owner.Navigation.PopModalAsync();
        }
    }
}
