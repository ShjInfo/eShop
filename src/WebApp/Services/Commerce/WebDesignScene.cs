namespace eShop.WebApp.Services.Commerce;
public static class WebDesignScene
{
    public static string Location(string? kind,int product=0,bool open=false)
    {
        var path=kind switch{"product"=>"/operations/products","promotion"=>"/operations/map-promotion",_=>"/operations/storefront"};
        var query=product>0?$"?product={product}":"";
        if(open&&eShop.ShopDesign.ShopDesignKinds.Valid(kind))query+=(query.Length==0?"?":"&")+"design="+kind;
        return path+query;
    }
}
