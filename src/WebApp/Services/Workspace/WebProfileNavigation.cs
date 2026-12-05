namespace eShop.WebApp.Services.Workspace;

public static class WebProfileNavigation
{
    public static readonly (string Title,(string Path,string Title,string Icon)[] Links)[] Groups=[
        ("账号与资料",[("/profile/details","个人资料","person"),("/profile/addresses","收货地址","小区街图")]),
        ("交易提醒",[("/profile/trade-reminders","交易提醒","applications")]),
        ("小区服务",[("/profile/community-service","本小区服务","小区街图")]),
        ("我的消费",[("/user/orders","我的订单","applications"),("/profile/points","我的积分","coupon"),("/profile/coupons","券包","coupon"),("/discover","浏览店铺","shops")])
    ];
    public static bool IsCurrent(string path,string target)=>path==target
        ||target=="/user/orders"&&path.StartsWith("/user/orders/",StringComparison.Ordinal);
    public static (string? Group,string Title,string? ParentUrl,string? ParentTitle) Breadcrumb(string path)
    {
        foreach(var group in Groups)
            foreach(var item in group.Links)
                if(IsCurrent(path,item.Path))
                    return(group.Title,path==item.Path?item.Title:path switch{
                        _ when path.StartsWith("/user/orders/",StringComparison.Ordinal)=>"订单详情",
                        _=>item.Title
                    },path==item.Path?null:item.Path,path==item.Path?null:item.Title);
        return(null,"账号概览",null,null);
    }
}
