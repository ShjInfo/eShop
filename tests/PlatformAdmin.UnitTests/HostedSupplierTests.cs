using System.Net;
using System.Net.Http.Json;
using eShop.Suppliers;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.Configuration;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace PlatformAdmin.UnitTests;
public sealed partial class ShopApplicationTests
{
    [TestMethod]
    public Task HostedSupplierRoutesRequireOwnerForListsAndPrivateDocuments()=>WithCommerceAsync(async(_,db,id,config)=>
    {
        await using var app=await TestAppAsync(selfHostingSettings:config.AsEnumerable());using var client=app.GetTestClient();
        var url=$"/api/hosted-shops/{id}/api/catalog/suppliers";var request=new SaveSupplier("私有供货商","联系人","13800000000","营业执照","税务登记","生产许可","检验报告","客户评价",[],0);
        Assert.AreEqual(HttpStatusCode.Unauthorized,(await client.GetAsync(url)).StatusCode);
        client.DefaultRequestHeaders.Authorization=new("Bearer","customer-token");client.DefaultRequestHeaders.Add("X-Test-User","customer");
        Assert.AreEqual(HttpStatusCode.Forbidden,(await client.GetAsync(url)).StatusCode);Assert.AreEqual(HttpStatusCode.Forbidden,(await client.PostAsJsonAsync(url,request)).StatusCode);
        Assert.AreEqual(HttpStatusCode.Forbidden,(await client.GetAsync(url+"/options")).StatusCode);
        client.DefaultRequestHeaders.Remove("X-Test-User");client.DefaultRequestHeaders.Add("X-Test-User","shop-owner");
        var owner=(await Repository.GetShopOwnershipAsync(id,CancellationToken.None)).OwnerPersonGuid!.Value;client.DefaultRequestHeaders.Add("X-Test-Person",owner.ToString());
        var created=await client.PostAsJsonAsync(url,request);Assert.AreEqual(HttpStatusCode.OK,created.StatusCode);var supplier=(await created.Content.ReadFromJsonAsync<ShopSupplier>())!;
        Assert.AreEqual(supplier.Id,(await client.GetFromJsonAsync<List<SupplierOption>>(url+"/options"))!.Single().Id);
        var productUrl=$"/api/hosted-shops/{id}/api/catalog/items";
        var productResponse=await client.PostAsJsonAsync(productUrl,new {ProductKey=Guid.NewGuid(),Name="带条码商品",Price=10,Barcode="0012345678905",SupplierId=supplier.Id,Published=false});
        Assert.AreEqual(HttpStatusCode.OK,productResponse.StatusCode);
        var product=(await productResponse.Content.ReadFromJsonAsync<eShop.Shop.API.ShopCatalogItem>())!;
        Assert.AreEqual("0012345678905",product.Barcode);Assert.AreEqual(supplier.Id,product.SupplierId);
        var filtered=(await client.GetFromJsonAsync<eShop.Shop.API.CatalogPage>(productUrl+"?includeUnpublished=true&supplierId="+supplier.Id))!;
        Assert.AreEqual(1L,filtered.Count);Assert.AreEqual(product.Id,filtered.Data.Single().Id);
        Assert.AreEqual(0L,(await client.GetFromJsonAsync<eShop.Shop.API.CatalogPage>(productUrl+"?includeUnpublished=true&supplierId="+long.MaxValue))!.Count);
        product.SupplierId=long.MaxValue;Assert.AreEqual(HttpStatusCode.BadRequest,(await client.PutAsJsonAsync(productUrl+"/"+product.Id,product)).StatusCode);
        supplier=(await client.GetFromJsonAsync<ShopSupplier>(url+"/"+supplier.Id))!;
        byte[] pdf="%PDF-1.7\nprivate supplier material"u8.ToArray();using var upload=new HttpRequestMessage(HttpMethod.Put,$"{url}/{supplier.Id}/documents/business-license"){Content=new ByteArrayContent(pdf)};
        upload.Headers.Add("X-Supplier-Revision",supplier.Revision.ToString());upload.Headers.Add("X-File-Name",Uri.EscapeDataString("营业执照.pdf"));
        Assert.AreEqual(HttpStatusCode.OK,(await client.SendAsync(upload)).StatusCode);CollectionAssert.AreEqual(pdf,await client.GetByteArrayAsync($"{url}/{supplier.Id}/documents/business-license"));
        client.DefaultRequestHeaders.Remove("X-Test-Person");client.DefaultRequestHeaders.Add("X-Test-Person",Guid.NewGuid().ToString());
        Assert.AreEqual(HttpStatusCode.Forbidden,(await client.GetAsync(url)).StatusCode);Assert.AreEqual(HttpStatusCode.Forbidden,(await client.GetAsync($"{url}/{supplier.Id}/documents/business-license")).StatusCode);
        Assert.AreEqual(HttpStatusCode.Forbidden,(await client.PutAsJsonAsync($"{url}/{supplier.Id}",request)).StatusCode);
        Assert.AreEqual(HttpStatusCode.Forbidden,(await client.DeleteAsync($"{url}/{supplier.Id}?revision=3")).StatusCode);
        client.DefaultRequestHeaders.Remove("X-Test-Person");client.DefaultRequestHeaders.Add("X-Test-Person",owner.ToString());
        Assert.AreEqual(HttpStatusCode.BadRequest,(await client.DeleteAsync($"{url}/{supplier.Id}")).StatusCode);
        Assert.AreEqual(HttpStatusCode.Conflict,(await client.DeleteAsync($"{url}/{supplier.Id}?revision=1")).StatusCode);
        Assert.AreEqual(HttpStatusCode.NoContent,(await client.DeleteAsync($"{url}/{supplier.Id}?revision=3")).StatusCode);
        Assert.AreEqual(HttpStatusCode.NotFound,(await client.GetAsync($"{url}/{supplier.Id}")).StatusCode);Assert.AreEqual(HttpStatusCode.NotFound,(await client.GetAsync($"{url}/{supplier.Id}/documents/business-license")).StatusCode);
    });
}
