using eShop.WebApp.Services.Operations;

namespace eShop.WebApp.Services.Workspace;

public static class WebOperationsNavigation
{
    public static string Group(string name)=>name switch{"商品"=>"商品管理","订单与收银"=>"订单管理","店铺客户"=>"店铺客户管理","财务"=>"财务管理",_=>name};
    public static IEnumerable<IGrouping<string,WebOperationModule>> Groups(string? role)=>WebOperationCatalog.Modules
        .Where(m=>m.Roles is null||m.Roles.Contains(role??"",StringComparer.Ordinal))
        .OrderBy(m=>Group(m.Group) switch{"店铺管理"=>0,"商品管理"=>1,"订单管理"=>2,"进销存"=>3,"财务管理"=>4,"店铺客户管理"=>5,_=>6}).GroupBy(m=>Group(m.Group));
    public static readonly (string Path,string Title,string Icon)[] Decoration=[
        ("/operations/storefront","Logo 与宣传图片","image"),("/operations/card-template","店铺名片模板","image"),
        ("/operations/location","店铺位置","小区街图"),("/operations/business-hours","店铺作息","clock"),("/operations/map-promotion","促销与街图展示","promotion")
    ];
    public static (string? Group,string Title) Breadcrumb(string path,string? role)
    {
        var module=Groups(role).SelectMany(g=>g).FirstOrDefault(m=>path==WebOperationCatalog.Url(m.Key));
        if(module is not null)return(Group(module.Group),module.Title);
        if(role=="Owner")foreach(var item in Decoration)if(path==item.Path)return("店铺装修",item.Title);
        if(path=="/operations/products"&&role=="Owner")return("商品管理","商品图片");
        if(path=="/operations/listing-templates"&&role=="Owner")return("商品管理","类目上架模板");
        return(null,"本店工作台");
    }
}
