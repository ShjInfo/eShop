using eShop.Community;
using eShop.CurrencyDisplay;
using eShop.Platform.Finance;
using eShop.WebApp.Services.Operations;

namespace eShop.WebApp.Services.Maintenance;
public sealed record WebMaintenanceModule(string Key,string Title,string Group,WebOperationView[] Views,WebOperationAction[] Actions,bool AdminOnly=true,bool District=false,string[]? Kinds=null);
public static partial class WebMaintenanceCatalog
{
    public static readonly WebMaintenanceModule[] Modules=Build();
    public static WebMaintenanceModule Module(string key)=>Modules.SingleOrDefault(m=>m.Key==key)??throw new KeyNotFoundException("没有此维护功能。");
    public static string Url(string module,string? view=null,string? id=null)=>module switch
    {
        "weather-settings" => "/maintenance/weather",
        "festival-calendar" => "/maintenance/festivals" + (id is null ? "" : "?id=" + Uri.EscapeDataString(id)),
        "life-tips" => "/maintenance/life-tips",
        "listing-templates" when view is null && id is null => "/maintenance/listing-library",
        _ => "/maintenance/work/" + module + "?view=" + Uri.EscapeDataString(view ?? Module(module).Views[0].Key)
             + (id is null ? "" : "&id=" + Uri.EscapeDataString(id))
    };
    public static bool IsCurrent(string path,WebMaintenanceModule module)=>path=="/maintenance/work/"+module.Key||path==Url(module.Key).Split('?')[0];
    private static WebMaintenanceModule[] Build(){
        WebOperationText.RegisterLabels(("InitializationState=初始化状态|ApplicationState=申请处理状态|LevelCaption=日志级别|Published=发布|CurrencyCodes=货币编码|Hours=办公时间|DisplayDays=展示天数|IntervalDays=间隔天数|TemplateId=名片模板|RecipientUserName=申请人|ApplicationId=申请编号|LocationIssues=位置修改与审核问题|SentMessageId=已发送审核私信|LogLevelId=日志级别|ActivityLogTypeId=活动类型|SystemKeyword=活动关键字|ActivityName=活动名称|OldActive=原启用状态|NewActive=新启用状态|PageUrl=页面地址|ReferrerUrl=来源页面|OwnerGlobalPersonId=店主身份编号|ShopCategoryId=店铺分类|StorageId=存储配置|AddressId=地址编号|Url=店铺地址标识|SslEnabled=启用 HTTPS|SecureUrl=安全访问地址|Hosts=主机名|ShortDescription=简短介绍|FullDescription=完整介绍|Shop=店铺登记资料|IsDisabled=平台停止运营|PlatformOperationState=平台运营状态|ExpectedRevision=当前状态版本|DisplayOrder=排序|Location=店铺位置|Latitude=纬度|Longitude=经度|OperationId=操作标识|ExpectedLocation=原位置|ExpectedLatitude=原纬度|ExpectedLongitude=原经度|Roles=账号角色|ExpectedRoles=原角色|ExpectedActive=原状态|AdminPassword=当前管理员密码|MaxAttachmentBytes=附件上限（字节）|Content=文件内容|Decision=审核决定|DistrictId=维护小区|PersonId=平台客户|ItemId=事项编号|DueAt=办理期限|OrderReference=原订单号|Office=公开服务点|Text=内容与依据|FileName=文件名称|Active=启用|Username=账号名|UserName=账号名|UserId=账号编号|PersonGuid=人员身份编号|ReadOnly=只读保护|Options=可选项|Message=处理说明|ResetCode=一次性重设凭据|ExpiresOnUtc=到期时间|ExpiresAt=到期时间|ShopId=店铺编号|OwnerName=店主|CommunityDistrictName=所属小区|StatusRevision=状态版本|DatabaseProvisioningStatus=初始化状态|DatabaseName=数据库名称|IsRegistered=登记完成|HostingMode=承载方式|ApplicantUserName=申请账号|ApplicantSubject=申请编号|ApplicantSubjectId=申请账号编号|ContactName=联系人|ReviewNote=审核意见|ReviewedOnUtc=审核时间|HasLogo=已附 Logo|HasBusinessLicense=已附营业执照|HasStorefront=已附门店照片|HasAgreementSigning=已附签署资料|HasSignedAgreementFile=已附签署文件|HasAgreementSignature=已附签名|AgreementSignerName=签署人|AgreementSignedOnUtc=签署时间|AgreementVersion=协议版本|AgreementName=协议文件|Categories=分类选项|Owners=店主候选|Storages=存储配置|Addresses=地址选项|Type=类型|Brand=品牌|AvailableStock=现有库存|CatalogType=商品分类|CatalogBrand=商品品牌|CategoryName=分类名称|TotalCount=总数|RowCount=记录数|Level=级别|ShortMessage=日志摘要|FullMessage=日志详情|IpAddress=访问地址|CreatedOn=创建时间|CreatedAt=创建时间|LastActivityAt=最近活动|RegisteredAt=注册时间|EmailConfirmed=邮箱已核验|PhoneNumber=联系电话|PhoneNumberConfirmed=电话已核验|TwoFactorEnabled=二次验证|LockoutEnabled=允许锁定|LockoutEnd=锁定截止|AccessFailedCount=验证失败次数|Specialty=专长|ConfirmedBy=已确认人员|Confirmations=确认次数|Headers=源表头|Rule=规则内容|Columns=字段对应|Direction=收支方向|Currency=币种|Publish=发布|CaptainName=小区团长|CaptainId=团长身份编号|Customers=辖区客户|Work=事务与投诉|Title=标题|Detail=详情|State=状态|Measure=处置措施|EvidenceSummary=证据摘要|Evidence=证据|WorkId=关联事项|JointWithAdmin=管理员共同议事|Participants=参与人员|AdminConfirmedBy=管理员确认|FilingNumber=备案号|FiledAt=备案时间|ExecutedAt=执行时间|ExecutionResult=执行结果|Records=办理记录|Files=证据附件|Notices=通知与活动|Withdrawn=已撤回|ReadBy=已读人员|History=履职记录|At=发生时间|ActorName=经办人|DistrictName=小区名称|Meetings=参加的会议|Draft=草稿|Severity=级别|Field=问题字段|Issue=审核问题|Issues=审核问题|Reason=原因与依据|Hidden=暂停公开展示|Approved=审核通过|Configuration=配置|BaseCurrency=记账基准币种|PlatformCurrency=默认显示货币|Currencies=可用显示货币|Rate=参考汇率|DecimalPlaces=小数位数|Symbol=符号|InputTokens=输入 Token|OutputTokens=输出 Token|UpdatedAt=更新时间").Split('|').Select(pair=>pair.Split('=',2)).Select(parts=>KeyValuePair.Create(parts[0],parts[1])));
        WebOperationView V(string key,string title,string path,string[]? filters=null,string id="id",string? detail=null,string? data=null)=>new(key,title,path,filters,id,detail,DataField:data);
        WebOperationAction A<T>(string key,string title,string path,bool selected=false,string method="POST",string[]? fields=null,string? source=null,string[]? views=null)=>new(key,title,path,typeof(T),method,selected,Fields:fields,BodySource:source,Views:views);
        WebOperationAction N(string key,string title,string path,bool selected=true)=>new(key,title,path,Selected:selected);
        return [
            new("festival-calendar","节日日历与街图创作","系统维护",[V("calendar","节日日历","api/platform/festivals")],[]),
            new("life-tips","生活小贴士","系统维护",[V("tips","生活小贴士","api/platform/life-tips")],[]),
            new("weather-settings","天气服务配置","系统维护",[V("settings","和风天气 JWT","api/platform/weather")],[]),
            new("shops","店铺列表","店铺管理",[V("shops","店铺资料","api/platform/shop-management",["search"],detail:"api/platform/shop-management/{id}")],[A<WebShopStatus>("status","停止／恢复平台运营","api/platform/shop-management/{id}/status",true,"PUT"),N("provision","初始化店铺装修包","api/platform/shops/{id}/provision")]),
            new("applications","店铺申请审核","店铺管理",[V("applications","申请列表","api/platform/shop-applications"),V("options","审核选项","api/platform/shop-applications/review-options"),V("issues","审核问题","api/platform/shop-applications/{applicationId}/review-issues",["applicationId"]),V("messages","申请往来私信","api/messages/shop-applications/{applicationId}",["applicationId"])],[A<WebReviewShop>("approve","审核通过／继续授权","api/platform/shop-applications/{id}/approve",true,fields:["shop","note"],views:["applications"]),A<WebReviewShop>("reject","拒绝本次申请","api/platform/shop-applications/{id}/reject",true,fields:["note"],views:["applications"]),A<WebApplicationLocation>("location","修正申请位置","api/platform/shop-applications/{id}/location",true,"PUT",["location","latitude","longitude","reason"],views:["applications"]),A<WebApplicationNotice>("notify","汇总审核问题并通知申请人","api/messages",true,fields:["subject","text"],views:["applications"]) with{ReplaySafe=true}]),
            new("registration","新建店铺与初始化","店铺管理",[V("shops","初始化状态","api/platform/shops"),V("options","登记参考选项","api/platform/shop-applications/review-options")],[A<WebRegisterShop>("register","新建店铺登记","api/platform/shops"),N("provision","启动装修包初始化","api/platform/shops/{id}/provision") with{Views=["shops"]}]),
            new("shop-categories","店铺分类","店铺管理",[V("categories","店铺分类","api/platform/shop-categories/")],[A<WebShopCategory>("edit","保存店铺分类","api/platform/shop-categories/{id}",true,"PUT",["name","description","published","displayOrder"])]),
            new("storefront","店铺装修审核","店铺管理",[V("storefront","店铺公开装修","api/platform/shop-management/{shopId}/storefront",["shopId"])],[A<WebStorefrontModeration>("moderate","审核店铺装修展示","api/platform/shop-management/{shopId}/storefront",method:"PUT",source:"api/platform/shop-management/{shopId}/storefront")]),
            new("contact-review","店铺联系资料审核","店铺管理",[V("contact","待审核联系资料","api/platform/shops/{shopId}/contact",["shopId"])],[A<WebContactReview>("review","审核联系资料","api/platform/shops/{shopId}/contact/review",source:"api/platform/shops/{shopId}/contact")]),
            new("agreement","平台开店协议","店铺管理",[V("options","当前协议版本","api/shop-applications/options")],[A<WebAgreementUpload>("upload","发布开店协议 PDF","api/platform/shop-agreement")]),
            new("customers","客户列表","客户管理",[V("customers","平台客户","api/platform/customers",["search"],"id")],[A<WebCustomerStatus>("status","启用／停用客户账号","api/platform/customers/accounts/{id}/status",true,"PUT",["active","reason"]),A<WebCustomerReset>("reset","签发密码重设凭据","api/platform/customers/accounts/{id}/reset-password",true)]),
            new("customer-roles","客户角色","客户管理",[V("roles","角色目录","api/platform/customer-roles"),V("accounts","客户列表","api/platform/customers",["search"],"id", "api/platform/customers/accounts/{id}/roles")],[A<WebCustomerRoles>("roles","保存客户角色","api/platform/customers/accounts/{id}/roles",true,"PUT",["roles","reason"],views:["accounts"])]),
            new("activities","平台活动日志","系统维护",[V("activities","活动记录","api/platform/activity-logs")],[]),
            new("logs","日志查看","系统维护",[V("logs","系统日志","api/platform/logs")],[]),
            new("currencies","币种与汇率","系统维护",[V("configuration","显示货币配置","api/currency-display")],[A<SaveCurrencyDisplay>("save","保存货币与汇率配置","api/platform/currency-display",method:"PUT",source:"api/currency-display"),A<FetchCurrencyRates>("latest","查询最新参考汇率","api/platform/currency-display/latest-rates")]),
            new("message-settings","私信设置","系统维护",[V("settings","附件设置","api/messages/settings")],[A<WebMessageConfiguration>("save","保存私信设置","api/messages/settings",method:"PUT",source:"api/messages/settings")]),
            new("financial-advisors","财务顾问登记","系统维护",[V("advisors","顾问目录","api/financial-services/advisors",id:"personId")],[A<FinancialAdvisorRegistration>("register","登记／更新财务顾问","api/financial-services/advisors",method:"PUT")]),
            new("recognition-rules","账单识别规则","系统维护",[V("rules","识别规则候选与版本","api/personal-ledger-recognition/rules")],[A<WebRuleReview>("review","审核识别规则","api/personal-ledger-recognition/rules/{id}/review",true)]),
            new("template-products","商品列表","商品模板",[V("products","平台商品模板","catalog:api/catalog/items?api-version=2.0",["name"],detail:"catalog:api/catalog/items/{id}?api-version=2.0")],[]),
            new("listing-templates","类目上架模板","商品模板",[V("templates","上架模板目录","api/platform/listing-templates",id:"code",detail:"api/platform/listing-templates/{id}")],[]),
            new("template-categories","商品分类","商品模板",[V("categories","商品分类","catalog:api/catalog/catalogtypes?api-version=2.0",["search"])],[]),
            new("template-brands","商品品牌","商品模板",[V("brands","商品品牌","catalog:api/catalog/catalogbrands?api-version=2.0",["search"])],[]),
            new("template-tags","商品标签","商品模板",[V("tags","商品标签","api/platform/product-tags",["search"])],[]),
            ..CommunityModules()
        ];
    }
    private static WebMaintenanceModule[] CommunityModules(){
        WebOperationView V(string key,string title,string? data=null)=>new(key,title,"api/community-captains",["districtId"],DataField:data);
        WebOperationAction C(string key,string title,bool selected,string[] fields,bool admin=false,string? view=null)=>new(key,title,"api/community-captains/districts/{districtId}/commands",typeof(CommunityCommand),Selected:selected,Roles:admin?["PlatformAdmin"]:["PlatformAdmin","Captain"],Fields:fields,Views:view is null?null:[view]);
        WebMaintenanceModule[] modules=[
            new("districts","小区列表与任命","小区管理",[new("districts","辖区与任命","api/community-captains",DataField:"districts")],[new("create","增加小区","api/community-captains/districts",typeof(CommunityCommand),Fields:["name","text"]),C("configure","修改小区名称与状态",true,["name","active","text"],true),C("center","地图设置小区中心",true,["center","text"],true),C("appoint","任命本区团长",true,["personId","text"],true),C("revoke-captain","撤销团长任命",true,["text"],true),C("shop","配置店铺归属",true,["shopId","active","text"],true),C("customer","配置客户归属",true,["personId","active","text"],true),new("resolve","查找团长候选账号","api/community-captains/candidates/resolve",typeof(CommunityCommand),Fields:["name"])]),
            new("community-dashboard","团长工作台","小区维护",[V("district","辖区概况"),new("meetings","参加的会议","api/community-captains",DataField:"meetings")],[],false,true),
            new("community-shops","辖区店铺","小区维护",[V("shops","辖区店铺","shops")],[],false,true),
            new("community-customers","辖区客户","小区维护",[V("customers","辖区客户","customers")],[],false,true),
            new("community-work","事务服务","小区维护",[V("work","事项记录","work")],[C("create-work","登记事务／投诉／履职／交接",false,["name","kind","text","shopId","personId","dueAt"]),C("work","更新事项进度",true,["state","text"]),C("attach","补充证据附件",true,["data"]),C("request-assistance","请求平台协助",true,["text"]),C("propose","提报会议处置",true,["kind","text","shopId","personId","orderReference","amount"])],false,true),
            new("community-decisions","会议与处置","小区维护",[V("decisions","处置议题与备案","decisions")],[C("discuss","提交协商意见",true,["text"]),C("confirm","确认本次协商意见",true,["text"]),C("file","提交备案",true,["text"]),C("withdraw-decision","撤回处置议题",true,["text"]),C("execute","执行已备案处置",true,["text"])],false,true),
            new("community-meetings","参加的团长会议","小区维护",[new("meetings","会议协商","api/community-captains",IdField:"decision.id",DataField:"meetings")],[C("discuss","提交本次协商意见",true,["text"]),C("confirm","确认协商一致",true,["text"])],false),
            new("community-notices","通知与活动","小区维护",[V("notices","通知与活动","notices")],[C("notice","发布本区通知／活动",false,["name","kind","text"]),C("withdraw-notice","撤回通知／活动",true,["text"])],false,true),
            new("community-office","团长办公地点","小区维护",[V("office","公开服务点","office")],[C("office","保存服务点资料",false,["office","text"])],false,true)
        ];
        var work=modules.Single(m=>m.Key=="community-work");
        return [..modules,work with{Key="community-complaints",Title="投诉整改",Kinds=["投诉","整改","申诉"]},work with{Key="community-reports",Title="履职与交接",Kinds=["履职报告","交接"]}];
    }
}
