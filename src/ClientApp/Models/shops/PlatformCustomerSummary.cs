using System.Text.Json.Serialization;

namespace eShop.ClientApp.Models.Shops;

public sealed record PlatformCustomerSummary(
    string Id, Guid? PersonGuid, string Username, string Email, bool Active)
{
    public string NormalizedUserName{get;init;}
    public string NormalizedEmail{get;init;}
    public bool EmailConfirmed{get;init;}
    public string PhoneNumber{get;init;}
    public bool PhoneNumberConfirmed{get;init;}
    public bool TwoFactorEnabled{get;init;}
    public bool LockoutEnabled{get;init;}
    public DateTimeOffset? LockoutEnd{get;init;}
    public int AccessFailedCount{get;init;}
    public string Name{get;init;}
    public string LastName{get;init;}
    public Guid? AddressId{get;init;}
    public string MachineId{get;init;}
    public DateTime? RegisteredAt{get;init;}
    public DateTime? FirstActivedTime{get;init;}
    public DateTime LastActivityAt{get;init;}
    public DateTime? GuestExpiresAt{get;init;}
    public DateTime? LastUsernameChangedAt{get;init;}
    public TimeSpan AccTimeSpan{get;init;}
    public string MaskedCardNumber{get;init;}
    public int CardType{get;init;}
    public string CardHolderName{get;init;}
    public string Expiration{get;init;}
    public bool HasCardSecurityNumber{get;init;}
    public bool HasPassword{get;init;}
    public bool HasSecurityStamp{get;init;}
    public bool HasConcurrencyStamp{get;init;}
    public string[] Roles{get;init;}=[];
    [JsonIgnore]
    public string StatusText => Active ? "启用" : "停用";
    [JsonIgnore]
    public string RegisteredAtText=>Time(RegisteredAt);
    [JsonIgnore]
    public string LastActivityAtText=>Time(LastActivityAt);
    [JsonIgnore]
    public string RolesText=>Roles is {Length:>0}?string.Join("、",Roles.Select(RoleCaption).Distinct()):"—";
    public static string RoleCaption(string role)=>role?.ToUpperInvariant() switch
    {
        "REGISTERED"=>"注册客户",
        "COMMUNITYCAPTAINS"=>"小区团长",
        "PLATFORMADMINISTRATORS"=>"平台管理员",
        "ADMINISTRATORS"=>"管理员",
        "SHOPADMINISTRATOR" or "SHOPADMINISTRATORS"=>"商家",
        "INVESTORS"=>"投资人",
        "CASHIER"=>"收银员",
        "ACCOUNTANT"=>"会计",
        "PLATFORMLEDGERREADERS"=>"账本读者",
        "GUESTS"=>"游客",
        "FORUM MODERATORS"=>"社区版主",
        "VENDORS"=>"供应商",
        "SALESMANAGER"=>"销售经理",
        "AFTERSALE"=>"售后服务",
        "PLATFORMBUYERS"=>"平台采购",
        "PLATFORMPROCUREMENTFINANCE"=>"平台采购财务",
        _=>role
    };
    [JsonIgnore]
    public IReadOnlyList<CustomerDetailPill> Details=>DetailDefinitions.Select(definition=>
        new CustomerDetailPill(definition.Title,string.IsNullOrWhiteSpace(definition.Value(this))?"—":definition.Value(this))).ToArray();

    private static IReadOnlyList<CustomerDetailDefinition> DetailDefinitions{get;}=
    [
        new("账号编号",x=>x.Id),new("人员关联编号",x=>Text(x.PersonGuid)),
        new("名字",x=>x.Name),new("姓氏",x=>x.LastName),new("邮箱",x=>x.Email),new("电话号码",x=>x.PhoneNumber),
        new("标准化用户名",x=>x.NormalizedUserName),new("标准化邮箱",x=>x.NormalizedEmail),
        new("邮箱已验证",x=>YesNo(x.EmailConfirmed)),new("电话已验证",x=>YesNo(x.PhoneNumberConfirmed)),
        new("双重验证",x=>YesNo(x.TwoFactorEnabled)),new("允许锁定",x=>YesNo(x.LockoutEnabled)),
        new("锁定截止时间",x=>Time(x.LockoutEnd)),new("登录失败次数",x=>x.AccessFailedCount.ToString()),
        new("地址编号",x=>Text(x.AddressId)),new("设备标识",x=>x.MachineId),
        new("首次激活时间",x=>Time(x.FirstActivedTime)),new("游客到期时间",x=>Time(x.GuestExpiresAt)),
        new("用户名修改时间",x=>Time(x.LastUsernameChangedAt)),new("累计时长",x=>x.AccTimeSpan.ToString("c")),
        new("银行卡号（脱敏）",x=>x.MaskedCardNumber),new("卡类型编号",x=>x.CardType.ToString()),
        new("持卡人姓名",x=>x.CardHolderName),new("卡有效期",x=>x.Expiration),
        new("卡安全码状态",x=>Configured(x.HasCardSecurityNumber)),new("密码状态",x=>Configured(x.HasPassword)),
        new("安全戳状态",x=>Configured(x.HasSecurityStamp)),new("并发戳状态",x=>Configured(x.HasConcurrencyStamp))
    ];
    private static string YesNo(bool value)=>value?"是":"否";
    private static string Configured(bool value)=>value?"已设置":"未设置";
    private static string Text(object value)=>value?.ToString()??"—";
    private static string Time(DateTime? value)=>value.HasValue?value.Value.ToLocalTime().ToString("yyyy-MM-dd HH:mm:ss"):"—";
    private static string Time(DateTimeOffset? value)=>value.HasValue
        ?value.Value==DateTimeOffset.MaxValue?"长期锁定":value.Value.ToLocalTime().ToString("yyyy-MM-dd HH:mm:ss"):"—";
    private sealed record CustomerDetailDefinition(string Title,Func<PlatformCustomerSummary,string> Value);
}

// 与 PlatformLogPage / PlatformActivityPage 同构的分页信封，后端 PlatformCustomerPage 的客户端对应物。
public sealed record PlatformCustomerPage(List<PlatformCustomerSummary> Items,int TotalCount,int Page,int PageSize);

public sealed record CustomerDetailPill(string Title,string Text);
