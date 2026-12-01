using eShop.Shop.API;
using eShop.StoreCommerce;
using eShop.Suppliers;

namespace eShop.WebApp.Services.Operations;
public sealed record WebCatalogEdit(Guid ProductKey,string Name,decimal Price,string? Description,string? Barcode,long? SupplierId,string? CatalogTypeName,string? CatalogBrandName,string[]? Tags,ShopVariantConfiguration? Variants,ShopProductPurchaseFields? PurchaseFields,bool Published=false);
public sealed record WebSupplierDocument(long Revision,string Kind,string FileName,string ContentType,byte[] Data);
public static partial class WebOperationCatalog
{
    private static WebOperationModule[] CommerceModules(){
        string[] owner=["Owner"];
        WebOperationAction A<T>(string key,string title,string path,bool selected=false,string method="POST",string[]? fields=null)=>new(key,title,path,typeof(T),method,selected,owner,fields);
        WebOperationAction N(string key,string title,string path,bool selected=true,string method="POST")=>new(key,title,path,null,method,selected,owner);
        var modules=new List<WebOperationModule>{
            new("catalog","商品列表","商品",[new("catalog","本店商品","api/catalog/items?includeUnpublished=true",["name","published","category","brand","tag","supplierId"],Detail:"api/catalog/items/{id}?includeUnpublished=true")],[A<WebCatalogEdit>("create","新建商品","api/catalog/items"),A<WebCatalogEdit>("edit","编辑商品","api/catalog/items/{id}",true,"PUT"),N("publish","发布商品","api/catalog/items/{id}/publish"),N("unpublish","下架商品","api/catalog/items/{id}/unpublish"),N("delete","删除商品","api/catalog/items/{id}",method:"DELETE")],owner),
            new("suppliers","供货商","商品",[new("suppliers","供货商列表","api/catalog/suppliers",["search"],Detail:"api/catalog/suppliers/{id}")],[A<SaveSupplier>("create","新增供货商","api/catalog/suppliers"),A<SaveSupplier>("edit","修改供货商","api/catalog/suppliers/{id}",true,"PUT"),N("delete","删除供货商","api/catalog/suppliers/{id}?revision={revision}",method:"DELETE"),A<WebSupplierDocument>("document","上传供货商证照","api/catalog/suppliers/{id}/documents",true,"PUT")],owner),
            new("expiry-settings","商品效期设置","商品",[new("settings","商品保质期","api/shop/inventory/expiry/products/{productId}",["productId"],"productId","api/shop/inventory/expiry/products/{id}")],[A<ShopProductExpirySettings>("save","保存商品效期","api/shop/inventory/expiry/products/{productId}",method:"PUT") with{BodySource="api/shop/inventory/expiry/products/{productId}"}],owner),
            new("bundles","商品组合","商品",[new("bundles","商品组合","api/bundles")],[A<eShop.Bundles.ShopBundle>("create","新增商品组合","api/bundles"),A<eShop.Bundles.ShopBundle>("edit","修改商品组合","api/bundles/{id}",true,"PUT"),N("delete","删除商品组合","api/bundles/{id}",method:"DELETE")],owner),
            new("attributes","商品属性","商品",[new("attributes","属性定义","api/attribute-definitions")],[A<StoreAttributeInput>("create","新增属性定义","api/attribute-definitions"),A<StoreAttributeInput>("edit","修改属性定义","api/attribute-definitions/{id}",true,"PUT"),N("delete","删除属性定义","api/attribute-definitions/{id}",method:"DELETE")],owner),
            new("coupons","优惠券管理","促销活动",[new("coupons","优惠券","api/coupons")],[A<eShop.Coupons.ShopCoupon>("create","新增优惠券","api/coupons"),A<eShop.Coupons.ShopCoupon>("edit","修改优惠券","api/coupons/{id}",true,"PUT"),N("delete","删除优惠券","api/coupons/{id}",method:"DELETE")],owner),
            new("tasks","任务与活动券","促销活动",[new("tasks","任务活动","api/tasks",IdField:"task.code"),new("templates","活动券模板","api/tasks/templates",IdField:"template.code"),new("statistics","任务统计","api/tasks/statistics")],[A<StoreTaskInput>("task","新增任务活动","api/tasks"),A<StoreTaskInput>("edit-task","修改任务活动","api/tasks",true,fields:["name","kind","threshold","period","couponCode","enabled"]) with{Views=["tasks"]},A<StoreCouponTemplate>("template","新增活动券模板","api/tasks/templates"),A<StoreCouponTemplate>("edit-template","修改活动券模板","api/tasks/templates/{id}",true,"PUT") with{Views=["templates"]}],owner),
            new("reviews","商品评价","商品",[new("reviews","客户评价","api/reviews",["productName","rating","replied","from","until"],"reviewId")],[A<StoreReviewReplyInput>("reply","回复评价","api/reviews/{id}/reply",true,"PUT"),N("remove-reply","撤回回复","api/reviews/{id}/reply",method:"DELETE")],owner),
            new("promotions","商品促销活动","促销活动",[new("products","商品活动配置","api/catalog/items?includeUnpublished=true",["name"],Detail:"api/catalog/items/{id}?includeUnpublished=true")],[A<WebCatalogEdit>("edit","编辑优惠、阶梯价、试用与抽奖","api/catalog/items/{id}",true,"PUT",["variants"])],owner),
            new("analysis","经营分析","财务",[new("orders","订单毛利","api/shop/reports/gross-profit/orders",["from","to","search"],IdField:"orderId",Detail:"api/shop/reports/gross-profit/order/{id}"),new("products","商品毛利","api/shop/reports/gross-profit/products",["from","to","search"]),new("customers","客户毛利","api/shop/reports/gross-profit/customers",["from","to","search"])],[])
        };
        foreach(var (key,title) in new[]{("categories","商品分类"),("brands","商品品牌"),("tags","商品标签")})modules.Add(new(key,title,"商品",[new(key,title,"api/catalog/metadata/"+key,["search"])],[A<ShopMetadataEdit>("create","新增"+title,"api/catalog/metadata/"+key),A<ShopMetadataEdit>("edit","修改"+title,"api/catalog/metadata/"+key+"/{id}",true,"PUT"),N("delete","删除"+title,"api/catalog/metadata/"+key+"/{id}",method:"DELETE")],owner));
        return modules.ToArray();
    }
}
