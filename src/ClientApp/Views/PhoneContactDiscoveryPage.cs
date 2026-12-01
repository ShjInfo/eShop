using System.Text;
using System.Text.Json;
using eShop.ClientApp.Services.Identity;
using eShop.ClientApp.Services.Shops;
using Communication=Microsoft.Maui.ApplicationModel.Communication;

namespace eShop.ClientApp.Views;

public sealed class PhoneContactDiscoveryPage : ContentPage
{
    private readonly CancellationTokenSource _lifetime=new();
    private readonly CustomerContext _customers;
    private readonly CustomerContext.Scope _scope;
    private readonly ShopRegistrationService _service;
    private bool _closed;
#if WINDOWS
    private readonly Switch _allow=new();
    private readonly Label _status=new(){FontSize=12};
    private bool _loading=true;
#endif
    public PhoneContactDiscoveryPage(ShopRegistrationService service,CustomerContext customers,CustomerContext.Scope scope)
    {
        _service=service;_customers=customers;_scope=scope;Title="发现通讯录好友";
        var close=new Button{Text="关闭",FontSize=13,MinimumHeightRequest=40};close.Clicked+=async(_,_)=>await Navigation.PopModalAsync();
        var header=new Grid{Padding=new Thickness(16,8),ColumnDefinitions=[new(GridLength.Star),new(GridLength.Auto)]};
        header.Add(new Label{Text=Title,FontSize=16,VerticalOptions=LayoutOptions.Center});header.Add(close,1);
        var layout=new Grid{RowDefinitions=[new(GridLength.Auto),new(GridLength.Star)]};layout.Add(header);
#if WINDOWS
        var content=new VerticalStackLayout{Padding=20,Spacing=12,Children={
            new Label{Text="隐私设置",FontSize=14},
            new Label{Text="允许通过已验证手机号找到我",FontSize=14},_allow,
            new Label{Text="默认关闭。仅开启发现的注册客户可按号码匹配你的站内名片，不公开手机号。申请仍需你同意，私聊仍需双方核对设备。",FontSize=12},
            new Label{Text="手机通讯录发现请在 Android 端操作。本机备注和候选不上传，已发出的申请及同意结果在三端通讯录同步。",FontSize=12},_status}};
        layout.Add(content,0,1);_allow.Toggled+=async(_,_)=>{if(_loading||_closed)return;await SaveWindowsAsync();};
#else
        var view=new HybridWebView{HybridRoot="contactdiscovery",DefaultFile="native.html"};
        view.SetInvokeJavaScriptTarget(new Bridge(this));layout.Add(view,0,1);
#endif
        Content=layout;_customers.Changed+=AccountChanged;
    }
    protected override void OnAppearing(){base.OnAppearing();
#if WINDOWS
        _=LoadWindowsAsync();
#endif
    }
    protected override void OnDisappearing(){_closed=true;_lifetime.Cancel();_customers.Changed-=AccountChanged;base.OnDisappearing();}
    private void AccountChanged(){if(!_customers.IsCurrent(_scope)){_closed=true;_lifetime.Cancel();MainThread.BeginInvokeOnMainThread(()=>{Content=new Label{Text="账号已变化，请关闭后重新打开。",Padding=20};});}}
    private void Check(){if(_closed||!_customers.IsCurrent(_scope))throw new InvalidOperationException("账号已变化，请重新打开联系人发现。");}
#if WINDOWS
    private async Task LoadWindowsAsync(){try{Check();using var data=JsonDocument.Parse(await _service.ContactDiscoveryAsync("settings","{}",_lifetime.Token));Check();_loading=true;_allow.IsToggled=data.RootElement.GetProperty("allowPhoneDiscovery").GetBoolean();_allow.IsEnabled=data.RootElement.GetProperty("phoneVerified").GetBoolean();_status.Text=_allow.IsEnabled?"可随时关闭；关闭后原有联系人保留。":"请先在账号安全中验证手机号。";}catch(Exception){_status.Text="无法读取发现设置，请稍后重新打开。";}finally{_loading=false;}}
    private async Task SaveWindowsAsync(){try{using var state=JsonDocument.Parse(await _service.ContactDiscoveryAsync("settings","{}",_lifetime.Token));Check();var body="{\"discoverContacts\":"+(state.RootElement.GetProperty("discoverContacts").GetBoolean()?"true":"false")+",\"allowPhoneDiscovery\":"+(_allow.IsToggled?"true":"false")+",\"consentVersion\":1}";await _service.ContactDiscoveryAsync("save",body,_lifetime.Token);Check();_status.Text="设置已保存。";}catch(Exception){await LoadWindowsAsync();}}
#endif
    public sealed class Bridge(PhoneContactDiscoveryPage page)
    {
        public string Context(){page.Check();return OperatingSystem.IsAndroid()?"android":"other";}
        public async Task<string> Query(string action,string body)
        {
            try{
                page.Check();if(body is null||body.Length>131072)return "400\n请求过大。";
                if(action is "pick" or "read"){
                    if(!OperatingSystem.IsAndroid())return "400\n请在 Android 端选择手机联系人。";
                    using var settings=JsonDocument.Parse(await page._service.ContactDiscoveryAsync("settings","{}",page._lifetime.Token));page.Check();
                    if(!settings.RootElement.GetProperty("discoverContacts").GetBoolean())return "409\n请先主动开启发现通讯录好友。";
                    return await MainThread.InvokeOnMainThreadAsync(async()=>{
                        page.Check();
#if ANDROID
                        if(action=="pick"){
                            var activity=Microsoft.Maui.ApplicationModel.Platform.CurrentActivity as eShop.ClientApp.MainActivity??throw new InvalidOperationException("当前无法打开联系人选择器。");
                            var selected=await activity.PickDiscoveryPhoneAsync(page._lifetime.Token);page.Check();
                            using var pickedBuffer=new MemoryStream();using(var writer=new Utf8JsonWriter(pickedBuffer)){
                                writer.WriteStartArray();if(selected is {} value){writer.WriteStartObject();writer.WriteString("name",value.Name);writer.WriteString("phone",value.Phone);writer.WriteEndObject();}writer.WriteEndArray();
                            }
                            return "200\n"+Encoding.UTF8.GetString(pickedBuffer.ToArray());
                        }
#endif
                        if(action=="read"&&!await page.DisplayAlertAsync("读取手机通讯录","号码和备注只在本机整理；仅所选号码的加密匹配数据用于发现。你可取消并改为逐个选择联系人。","继续","取消"))return "200\n[]";
                        var permission=await Permissions.CheckStatusAsync<Permissions.ContactsRead>();
                        if(permission!=PermissionStatus.Granted)permission=await Permissions.RequestAsync<Permissions.ContactsRead>();
                        page.Check();if(permission!=PermissionStatus.Granted)return "403\n未获通讯录权限，仍可使用扫码或邀请链接添加。";
                        IEnumerable<Communication.Contact> contacts;
                        if(action=="pick"){var selected=await Communication.Contacts.Default.PickContactAsync();contacts=selected is null?[]:[selected];}
                        else contacts=await Communication.Contacts.Default.GetAllAsync(page._lifetime.Token)??[];
                        page.Check();using var buffer=new MemoryStream();using(var writer=new Utf8JsonWriter(buffer)){
                            writer.WriteStartArray();var count=0;
                            foreach(var contact in contacts)foreach(var number in contact.Phones){
                                if(count++>=2048)break;
                                writer.WriteStartObject();writer.WriteString("name",contact.DisplayName??"本机联系人");writer.WriteString("phone",number.PhoneNumber);writer.WriteEndObject();
                            }
                            writer.WriteEndArray();
                        }
                        page.Check();return "200\n"+Encoding.UTF8.GetString(buffer.ToArray());
                    });
                }
                var result=await page._service.ContactDiscoveryAsync(action,body,page._lifetime.Token);page.Check();return "200\n"+result;
            }catch(OperationCanceledException){return "409\n页面已关闭或账号已变化。";}
            catch(Exception ex){return "400\n"+(ex is InvalidOperationException?ex.Message:"操作未完成，请重新核对设置后再试。");}
        }
    }
}
