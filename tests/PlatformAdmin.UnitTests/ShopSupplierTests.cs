using Dapper;
using eShop.Suppliers;
using eShop.Shop.API;
using eShop.PlatformAdmin.API;
using Microsoft.AspNetCore.Hosting;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.FileProviders;
using Microsoft.Extensions.Options;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Npgsql;

namespace PlatformAdmin.UnitTests;

[TestClass,DoNotParallelize]
public sealed class ShopSupplierTests
{
    [TestMethod]
    public async Task SupplierDataDocumentsProductLinksAndConcurrencyArePersistedPerShop()
    {
        var configured=Environment.GetEnvironmentVariable("ESHOP_TEST_PLATFORM_CONNECTION");if(string.IsNullOrWhiteSpace(configured))Assert.Inconclusive("Set ESHOP_TEST_PLATFORM_CONNECTION.");
        var databases=Enumerable.Range(0,2).Select(x=>"eshop_supplier_test_"+Guid.NewGuid().ToString("N")).ToArray();
        await using var master=new NpgsqlConnection(new NpgsqlConnectionStringBuilder(configured){Database="postgres",Pooling=false}.ConnectionString);await master.OpenAsync();
        var created=new List<string>();
        try
        {
            var repositories=new List<ShopCatalogRepository>();
            foreach(var database in databases)
            {
                await master.ExecuteAsync($"CREATE DATABASE \"{database}\"");created.Add(database);
                var connection=new NpgsqlConnectionStringBuilder(configured){Database=database}.ConnectionString;await using var db=new NpgsqlConnection(connection);
                using var schema=typeof(HostedShopCommerce).Assembly.GetManifestResourceStream("ShopHost.Runtime.Schema.sql")!;using var reader=new StreamReader(schema);await db.ExecuteAsync(await reader.ReadToEndAsync());
                await db.ExecuteAsync("INSERT INTO dbo.ShopInstance(Id,ShopInstanceKey,GlobalShopId,PlatformStoreId,OwnerGlobalPersonId,OwnerUsername,Name,PlatformBaseUrl) VALUES(1,@key,12,1,@owner,'test','测试店','http://localhost')",new{key=Guid.NewGuid(),owner=Guid.NewGuid()});
                var config=new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string,string?>{{"ConnectionStrings:shopdb",connection}}).Build();repositories.Add(new(config,new Host(),Options.Create(new ShopStorageOptions{Root=AppContext.BaseDirectory})));
            }
            var repo=repositories[0];var other=repositories[1];var ct=CancellationToken.None;
            var product=await repo.CreateItemAsync(new(){Name="供货商品甲",Price=10,Published=false},ct);
            var second=await repo.CreateItemAsync(new(){Name="供货商品乙",Price=20},ct);
            var request=new SaveSupplier("供货商甲","联系人甲","13800000000","营业执照号","税务登记号","生产许可证号","检验报告说明","客户反馈记录",[product.Id,second.Id],0);
            var supplier=await repo.SaveSupplierAsync(null,request,ct);Assert.HasCount(2,supplier.Products);Assert.AreEqual("营业执照号",supplier.BusinessLicense);
            Assert.AreEqual("客户反馈记录",(await repo.GetSupplierAsync(supplier.Id,ct))!.CustomerReviews);
            var list=await repo.GetSuppliersAsync("商品甲",0,20,ct);Assert.AreEqual(1L,list.Count);Assert.AreEqual(supplier.Id,list.Data.Single().Id);
            var target=await repo.GetItemsAsync(0,20,null,true,ct,productId:product.Id);Assert.HasCount(1,target.Data);Assert.AreEqual(product.Id,target.Data.Single().Id);
            Assert.AreEqual(0L,(await repo.GetItemsAsync(0,20,null,false,ct,productId:product.Id)).Count);
            await Assert.ThrowsExactlyAsync<SupplierOperationException>(()=>repo.SaveSupplierAsync(supplier.Id,request with{Revision=0},ct));
            await Assert.ThrowsExactlyAsync<SupplierOperationException>(()=>repo.SaveSupplierAsync(supplier.Id,request with{Revision=supplier.Revision,ProductIds=[int.MaxValue],Name="不应保存"},ct));
            Assert.AreEqual("供货商甲",(await repo.GetSupplierAsync(supplier.Id,ct))!.Name);
            byte[] pdf="%PDF-1.7\ntest supplier document"u8.ToArray();
            foreach(var kind in new[]{"business-license","tax-registration","production-license","inspection-report"})
            {
                var document=await repo.UploadSupplierDocumentAsync(supplier.Id,kind,supplier.Revision,"证件.pdf",new MemoryStream(pdf),ct);
                supplier=(await repo.GetSupplierAsync(supplier.Id,ct))!;Assert.AreEqual(document.Revision,supplier.Revision);CollectionAssert.AreEqual(pdf,(await repo.GetSupplierDocumentAsync(supplier.Id,kind,ct))!.Data);
            }
            Assert.HasCount(4,supplier.Documents);
            var oldRevision=supplier.Revision;byte[] png=[137,80,78,71,13,10,26,10,1];
            var replacement=await repo.UploadSupplierDocumentAsync(supplier.Id,"business-license",oldRevision,"更换.png",new MemoryStream(png),ct);Assert.AreEqual("image/png",replacement.Document.ContentType);
            await Assert.ThrowsExactlyAsync<SupplierOperationException>(()=>repo.UploadSupplierDocumentAsync(supplier.Id,"business-license",oldRevision,"过期.pdf",new MemoryStream(pdf),ct));
            await Assert.ThrowsExactlyAsync<SupplierOperationException>(()=>repo.UploadSupplierDocumentAsync(supplier.Id,"business-license",replacement.Revision,"非法.html",new MemoryStream("<html>bad</html>"u8.ToArray()),ct));
            await Assert.ThrowsExactlyAsync<SupplierOperationException>(()=>repo.UploadSupplierDocumentAsync(supplier.Id,"unknown",replacement.Revision,"证件.pdf",new MemoryStream(pdf),ct));
            await Assert.ThrowsExactlyAsync<SupplierOperationException>(()=>repo.UploadSupplierDocumentAsync(supplier.Id,"business-license",replacement.Revision,"超限.pdf",new MemoryStream(new byte[10*1024*1024+1]),ct));
            CollectionAssert.AreEqual(png,(await repo.GetSupplierDocumentAsync(supplier.Id,"business-license",ct))!.Data);
            supplier=await repo.SaveSupplierAsync(supplier.Id,request with{Revision=replacement.Revision,ProductIds=[second.Id],CustomerReviews="更新客户评价"},ct);Assert.HasCount(1,supplier.Products);Assert.HasCount(4,supplier.Documents);
            Assert.IsTrue(await repo.DeleteItemAsync(second.Id,ct));Assert.IsEmpty((await repo.GetSupplierAsync(supplier.Id,ct))!.Products);
            Assert.AreEqual(0L,(await other.GetSuppliersAsync(null,0,20,ct)).Count);Assert.IsNull(await other.GetSupplierDocumentAsync(supplier.Id,"business-license",ct));
            var independent=await other.SaveSupplierAsync(null,request with{ProductIds=[]},ct);Assert.AreEqual(supplier.Id,independent.Id);Assert.IsEmpty(independent.Documents);
            // The editor selects a primary supplier without deleting other supplier memberships.
            var extra=await repo.SaveSupplierAsync(null,request with{Name="另一供货商",ProductIds=[]},ct);
            var draft=(await repo.GetItemAsync(product.Id,ct,true))!;draft.Barcode=" 0012345678905 ";draft.SupplierId=extra.Id;
            var edited=(await repo.UpdateItemAsync(product.Id,draft,ct))!;
            Assert.AreEqual("0012345678905",edited.Barcode);Assert.AreEqual(extra.Id,edited.SupplierId);Assert.AreEqual("另一供货商",edited.SupplierName);
            Assert.AreEqual(product.Id,(await repo.GetSupplierAsync(extra.Id,ct))!.Products.Single().Id);
            draft.Barcode=null;draft.SupplierId=null;await repo.UpdateItemAsync(product.Id,draft,ct);
            edited=(await repo.GetItemAsync(product.Id,ct,true))!;Assert.AreEqual(extra.Id,edited.SupplierId);Assert.AreEqual("0012345678905",edited.Barcode);
            var beforeName=edited.Name;edited.Name="不能部分保存";edited.SupplierId=long.MaxValue;
            await Assert.ThrowsExactlyAsync<SupplierOperationException>(()=>repo.UpdateItemAsync(product.Id,edited,ct));
            Assert.AreEqual(beforeName,(await repo.GetItemAsync(product.Id,ct,true))!.Name);
            var countBefore=(await repo.GetItemsAsync(0,100,null,true,ct)).Count;
            await Assert.ThrowsExactlyAsync<SupplierOperationException>(()=>repo.CreateItemAsync(new(){Name="无效供货商",SupplierId=long.MaxValue},ct));
            Assert.AreEqual(countBefore,(await repo.GetItemsAsync(0,100,null,true,ct)).Count);
            draft.SupplierId=0;draft.Barcode="";await repo.UpdateItemAsync(product.Id,draft,ct);
            await using(var db=new NpgsqlConnection(new NpgsqlConnectionStringBuilder(configured){Database=databases[0]}.ConnectionString)){await db.OpenAsync(ct);await ShopSchemaMigrator.EnsureAsync(db,ct);}
            edited=(await repo.GetItemAsync(product.Id,ct,true))!;Assert.AreEqual(0L,edited.SupplierId);Assert.AreEqual("",edited.Barcode);
            Assert.HasCount(1,(await repo.GetSupplierAsync(extra.Id,ct))!.Products);
            draft.SupplierId=supplier.Id;await repo.UpdateItemAsync(product.Id,draft,ct);
            supplier=(await repo.GetSupplierAsync(supplier.Id,ct))!;
            supplier=await repo.SaveSupplierAsync(supplier.Id,request with{Revision=supplier.Revision,ProductIds=[product.Id]},ct);
            Assert.AreEqual(supplier.Id,(await repo.GetItemAsync(product.Id,ct,true))!.SupplierId);
            await Assert.ThrowsExactlyAsync<ArgumentException>(()=>repo.UpdateItemAsync(product.Id,new(){Name=beforeName,Barcode=new string('1',51)},ct));
            // Supplier filtering includes secondary memberships and applies before paging.
            for(var i=0;i<22;i++)await repo.CreateItemAsync(new(){Name="筛选商品"+i.ToString("D2"),SupplierId=extra.Id,Published=i%2==0,CatalogTypeName="筛选分类",CatalogBrandName="筛选品牌",Tags=["筛选标签"]},ct);
            var supplierPage=await repo.GetItemsAsync(0,20,null,true,ct,supplierId:extra.Id);
            Assert.AreEqual(23L,supplierPage.Count);Assert.HasCount(20,supplierPage.Data);
            var supplierNext=await repo.GetItemsAsync(1,20,null,true,ct,supplierId:extra.Id);Assert.HasCount(3,supplierNext.Data);
            Assert.IsFalse(supplierNext.Data.Any(x=>supplierPage.Data.Any(y=>y.Id==x.Id)));
            var combined=await repo.GetItemsAsync(0,20,"筛选商品",true,ct,published:true,category:"筛选分类",brand:"筛选品牌",tag:"筛选标签",supplierId:extra.Id);
            Assert.AreEqual(11L,combined.Count);Assert.IsTrue(combined.Data.All(x=>x.Published));
            Assert.AreEqual(1L,(await repo.GetItemsAsync(0,20,null,true,ct,productId:product.Id,supplierId:extra.Id)).Count);
            Assert.AreEqual(0L,(await repo.GetItemsAsync(0,20,null,true,ct,supplierId:long.MaxValue)).Count);
            extra=(await repo.GetSupplierAsync(extra.Id,ct))!;await repo.DeleteSupplierAsync(extra.Id,extra.Revision,ct);
            Assert.IsTrue((await repo.GetSupplierOptionsAsync(ct)).Any(x=>x.Id==supplier.Id));
            for(var i=0;i<21;i++)await repo.SaveSupplierAsync(null,request with{Name="分页供货商"+i,ProductIds=[]},ct);
            var first=await repo.GetSuppliersAsync(null,0,20,ct);var next=await repo.GetSuppliersAsync(null,1,20,ct);Assert.AreEqual(22L,first.Count);Assert.HasCount(20,first.Data);Assert.HasCount(2,next.Data);
            supplier=await repo.SaveSupplierAsync(supplier.Id,request with{Revision=supplier.Revision,ProductIds=[product.Id]},ct);
            Assert.AreEqual(409,(await Assert.ThrowsExactlyAsync<SupplierOperationException>(()=>repo.DeleteSupplierAsync(supplier.Id,supplier.Revision-1,ct))).StatusCode);
            Assert.IsNotNull(await repo.GetSupplierAsync(supplier.Id,ct));Assert.IsNotNull(await repo.GetSupplierDocumentAsync(supplier.Id,"business-license",ct));
            Assert.IsTrue(await repo.DeleteSupplierAsync(supplier.Id,supplier.Revision,ct));Assert.IsNull(await repo.GetSupplierAsync(supplier.Id,ct));Assert.IsNull(await repo.GetSupplierDocumentAsync(supplier.Id,"business-license",ct));
            Assert.IsNotNull(await repo.GetItemAsync(product.Id,ct,true));Assert.IsNotNull(await other.GetSupplierAsync(independent.Id,ct));
            Assert.AreEqual(0L,(await repo.GetSuppliersAsync("供货商甲",0,20,ct)).Count);Assert.IsFalse(await repo.DeleteSupplierAsync(supplier.Id,supplier.Revision,ct));
        }
        finally
        {
            NpgsqlConnection.ClearAllPools();foreach(var database in created){if(!System.Text.RegularExpressions.Regex.IsMatch(database,"^eshop_supplier_test_[a-f0-9]{32}$"))throw new InvalidOperationException();await master.ExecuteAsync($"DROP DATABASE \"{database}\" WITH (FORCE)");}
        }
    }
    private sealed class Host:IWebHostEnvironment
    {
        public string ApplicationName{get;set;}="Tests";public string EnvironmentName{get;set;}="Test";public string ContentRootPath{get;set;}=AppContext.BaseDirectory;public string WebRootPath{get;set;}=AppContext.BaseDirectory;
        public IFileProvider ContentRootFileProvider{get;set;}=new NullFileProvider();public IFileProvider WebRootFileProvider{get;set;}=new NullFileProvider();
    }
}
