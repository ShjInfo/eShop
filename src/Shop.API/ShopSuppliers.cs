using Dapper;
using Npgsql;
using eShop.Suppliers;
using eShop.ServiceDefaults;
using Microsoft.AspNetCore.Authorization;

namespace eShop.Shop.API;

public sealed class SupplierOperationException(string message,int statusCode):Exception(message){public int StatusCode{get;}=statusCode;}
public sealed record SupplierFile(byte[] Data,string FileName,string ContentType);

public sealed partial class ShopCatalogRepository
{
    private Task<NpgsqlConnection> OpenSuppliersAsync(CancellationToken ct)=>OpenConnectionAsync(ct);
    private static async Task LockProductSupplierAsync(NpgsqlConnection db,NpgsqlTransaction tx,long? supplierId,CancellationToken ct)
    {
        if(supplierId is >0 && !await db.ExecuteScalarAsync<bool>(new CommandDefinition("SELECT EXISTS(SELECT 1 FROM dbo.CatalogSupplier WHERE Id=@supplierId AND IsActive FOR UPDATE)",new{supplierId},tx,cancellationToken:ct)))
            throw new SupplierOperationException("所选供货商已停用、删除或不属于本店，请重新选择。",400);
    }
    private static async Task SaveProductSupplierAsync(NpgsqlConnection db,NpgsqlTransaction tx,int productId,long? supplierId,CancellationToken ct)
    {
        if(!supplierId.HasValue)return; // Older clients preserve the existing primary supplier.
        await db.ExecuteAsync(new CommandDefinition("UPDATE dbo.CatalogSupplierProduct SET IsPrimary=false WHERE ProductId=@productId AND IsPrimary",new{productId},tx,cancellationToken:ct));
        if(supplierId>0)
        {
            var exists=await db.ExecuteScalarAsync<bool>(new CommandDefinition("SELECT EXISTS(SELECT 1 FROM dbo.CatalogSupplierProduct WHERE SupplierId=@supplierId AND ProductId=@productId)",new{supplierId,productId},tx,cancellationToken:ct));
            await db.ExecuteAsync(new CommandDefinition("INSERT INTO dbo.CatalogSupplierProduct(SupplierId,ProductId,IsPrimary) VALUES(@supplierId,@productId,true) ON CONFLICT(SupplierId,ProductId) DO UPDATE SET IsPrimary=true",new{supplierId,productId},tx,cancellationToken:ct));
            if(!exists)await db.ExecuteAsync(new CommandDefinition("UPDATE dbo.CatalogSupplier SET Revision=Revision+1,UpdatedOnUtc=CURRENT_TIMESTAMP WHERE Id=@supplierId",new{supplierId},tx,cancellationToken:ct));
        }
    }
    public async Task<List<SupplierOption>> GetSupplierOptionsAsync(CancellationToken ct)
    {await using var db=await OpenSuppliersAsync(ct);return (await db.QueryAsync<SupplierOption>(new CommandDefinition("SELECT Id,Name FROM dbo.CatalogSupplier ORDER BY Name,Id",cancellationToken:ct))).AsList();}
    public async Task<SupplierPage> GetSuppliersAsync(string? search,int pageIndex,int pageSize,CancellationToken ct)
    {
        pageIndex=Math.Max(0,pageIndex);pageSize=Math.Clamp(pageSize,1,100);
        await using var db=await OpenSuppliersAsync(ct);
        const string predicate="""
            WHERE (@search='' OR s.Name ILIKE @like OR s.Contact ILIKE @like OR s.Phone ILIKE @like
                OR EXISTS(SELECT 1 FROM dbo.CatalogSupplierProduct sp JOIN dbo.Product p ON p.Id=sp.ProductId WHERE sp.SupplierId=s.Id AND NOT p.Deleted AND p.Name ILIKE @like))
            """;
        var term=search?.Trim()??"";
        using var result=await db.QueryMultipleAsync(new CommandDefinition($"SELECT COUNT(*) FROM dbo.CatalogSupplier s {predicate}; SELECT s.Id FROM dbo.CatalogSupplier s {predicate} ORDER BY s.Name,s.Id LIMIT @pageSize OFFSET @offset",new{search=term,like="%"+term+"%",pageSize,offset=(long)pageIndex*pageSize},cancellationToken:ct));
        var count=await result.ReadSingleAsync<long>();var ids=(await result.ReadAsync<long>()).ToArray();
        return new(pageIndex,pageSize,count,await ReadSuppliersAsync(db,ids,ct));
    }
    private static async Task<List<ShopSupplier>> ReadSuppliersAsync(NpgsqlConnection db,long[] ids,CancellationToken ct)
    {
        if(ids.Length==0)return [];
        var rows=await db.QueryAsync<SupplierRow>(new CommandDefinition("SELECT Id,Name,Contact,Phone,BusinessLicense,TaxRegistration,ProductionLicense,InspectionReport,CustomerReviews,Revision,UpdatedOnUtc,TaxId,BankName,BankAccount,PaymentTermsDays,CreditLimit,Address,Email,IsActive FROM dbo.CatalogSupplier WHERE Id=ANY(@ids) ORDER BY Name,Id",new{ids},cancellationToken:ct));
        var products=(await db.QueryAsync<SupplierProductRow>(new CommandDefinition("SELECT sp.SupplierId,p.Id::int Id,p.Name FROM dbo.CatalogSupplierProduct sp JOIN dbo.Product p ON p.Id=sp.ProductId WHERE sp.SupplierId=ANY(@ids) AND NOT p.Deleted ORDER BY p.Name,p.Id",new{ids},cancellationToken:ct))).ToLookup(x=>x.SupplierId);
        var documents=(await db.QueryAsync<SupplierDocumentRow>(new CommandDefinition("SELECT SupplierId,Kind,FileName,ContentType,octet_length(Data)::bigint Length,UpdatedOnUtc FROM dbo.CatalogSupplierDocument WHERE SupplierId=ANY(@ids) ORDER BY Kind",new{ids},cancellationToken:ct))).ToLookup(x=>x.SupplierId);
        return rows.Select(x=>new ShopSupplier(x.Id,x.Name,x.Contact,x.Phone,x.BusinessLicense,x.TaxRegistration,x.ProductionLicense,x.InspectionReport,x.CustomerReviews,x.Revision,x.UpdatedOnUtc,
            products[x.Id].Select(p=>new SupplierProductRef(p.Id,p.Name)).ToList(),documents[x.Id].Select(d=>new SupplierDocumentInfo(d.Kind,d.FileName,d.ContentType,d.Length,d.UpdatedOnUtc)).ToList())
        {
            TaxId=x.TaxId, BankName=x.BankName, BankAccount=x.BankAccount, PaymentTermsDays=x.PaymentTermsDays,
            CreditLimit=x.CreditLimit, Address=x.Address, Email=x.Email, IsActive=x.IsActive
        }).ToList();
    }
    public async Task<ShopSupplier?> GetSupplierAsync(long id,CancellationToken ct)
    {await using var db=await OpenSuppliersAsync(ct);return (await ReadSuppliersAsync(db,[id],ct)).SingleOrDefault();}
    public async Task<ShopSupplier> SaveSupplierAsync(long? id,SaveSupplier request,CancellationToken ct)
    {
        if(string.IsNullOrWhiteSpace(request.Name)||request.Name.Length>200||string.IsNullOrWhiteSpace(request.Contact)||request.Contact.Length>100||string.IsNullOrWhiteSpace(request.Phone)||request.Phone.Length>50)
            throw new SupplierOperationException("请填写商家名称（最多 200 字）、联系人（最多 100 字）和联系电话（最多 50 字）。",400);
        if(new[]{request.BusinessLicense,request.TaxRegistration,request.ProductionLicense,request.InspectionReport}.Any(x=>x?.Length>4000)||request.CustomerReviews?.Length>8000||request.ProductIds is null||request.ProductIds.Length>500||request.ProductIds.Any(x=>x<=0))
            throw new SupplierOperationException("资质说明最多 4000 字，客户评价最多 8000 字，每个供货商最多关联 500 个本店商品。",400);
        var finance=request.Finance;
        if(finance is not null&&(InvalidFinanceText(finance.TaxId,30)||InvalidFinanceText(finance.BankName,200)||
            InvalidFinanceText(finance.BankAccount,80)||InvalidFinanceText(finance.Address,500)||InvalidFinanceText(finance.Email,200)||
            finance.PaymentTermsDays is <0 or >365||
            finance.CreditLimit is {} credit&&(credit<0||credit>=100_000_000_000_000m||Math.Round(credit,4)!=credit)))
            throw new SupplierOperationException("供货商财务资料无效。账期为 0 至 365 天，信用额度最多四位小数。",400);
        var productIds=request.ProductIds.Distinct().Order().ToArray();await using var db=await OpenSuppliersAsync(ct);await using var tx=await db.BeginTransactionAsync(ct);
        if(finance is not null)await ShopOperationGate.EnsureWritableAsync(db,tx,ct);
        if(id.HasValue)
        {
            var revision=await db.ExecuteScalarAsync<long?>(new CommandDefinition("SELECT Revision FROM dbo.CatalogSupplier WHERE Id=@id FOR UPDATE",new{id},tx,cancellationToken:ct));
            if(!revision.HasValue)throw new SupplierOperationException("供货商不存在。",404);
            if(revision!=request.Revision)throw new SupplierOperationException("供货商已被修改，请刷新后重新编辑。",409);
        }
        var valid=(await db.QueryAsync<int>(new CommandDefinition("SELECT Id::int FROM dbo.Product WHERE Id=ANY(@productIds) AND NOT Deleted ORDER BY Id FOR UPDATE",new{productIds},tx,cancellationToken:ct))).ToArray();
        if(valid.Length!=productIds.Length)throw new SupplierOperationException("关联商品已删除或不属于本店，请刷新商品选项。",400);
        var values=new{ id,Name=request.Name.Trim(),Contact=request.Contact.Trim(),Phone=request.Phone.Trim(),BusinessLicense=request.BusinessLicense??"",TaxRegistration=request.TaxRegistration??"",ProductionLicense=request.ProductionLicense??"",InspectionReport=request.InspectionReport??"",CustomerReviews=request.CustomerReviews??""};
        var supplierId=await db.ExecuteScalarAsync<long>(new CommandDefinition(id.HasValue?"""
            UPDATE dbo.CatalogSupplier SET Name=@Name,Contact=@Contact,Phone=@Phone,BusinessLicense=@BusinessLicense,TaxRegistration=@TaxRegistration,
                ProductionLicense=@ProductionLicense,InspectionReport=@InspectionReport,CustomerReviews=@CustomerReviews,Revision=Revision+1,UpdatedOnUtc=CURRENT_TIMESTAMP WHERE Id=@id RETURNING Id
            """:"""
            INSERT INTO dbo.CatalogSupplier(Name,Contact,Phone,BusinessLicense,TaxRegistration,ProductionLicense,InspectionReport,CustomerReviews)
            VALUES(@Name,@Contact,@Phone,@BusinessLicense,@TaxRegistration,@ProductionLicense,@InspectionReport,@CustomerReviews) RETURNING Id
            """,values,tx,cancellationToken:ct));
        if(finance is not null)
        {
            await db.ExecuteAsync(new CommandDefinition("""
                UPDATE dbo.CatalogSupplier SET
                    TaxId=CASE WHEN @TaxId IS NULL THEN TaxId ELSE NULLIF(@TaxId,'') END,
                    BankName=CASE WHEN @BankName IS NULL THEN BankName ELSE NULLIF(@BankName,'') END,
                    BankAccount=CASE WHEN @BankAccount IS NULL THEN BankAccount ELSE NULLIF(@BankAccount,'') END,
                    Address=CASE WHEN @Address IS NULL THEN Address ELSE NULLIF(@Address,'') END,
                    Email=CASE WHEN @Email IS NULL THEN Email ELSE NULLIF(@Email,'') END,
                    PaymentTermsDays=COALESCE(@PaymentTermsDays,PaymentTermsDays),
                    CreditLimit=COALESCE(@CreditLimit,CreditLimit),IsActive=COALESCE(@IsActive,IsActive)
                WHERE Id=@supplierId
                """,new{supplierId,TaxId=finance.TaxId?.Trim(),BankName=finance.BankName?.Trim(),
                    BankAccount=finance.BankAccount?.Trim(),Address=finance.Address?.Trim(),Email=finance.Email?.Trim(),
                    finance.PaymentTermsDays,finance.CreditLimit,finance.IsActive},tx,cancellationToken:ct));
        }
        await db.ExecuteAsync(new CommandDefinition("DELETE FROM dbo.CatalogSupplierProduct WHERE SupplierId=@supplierId AND NOT(ProductId=ANY(@productIds)); INSERT INTO dbo.CatalogSupplierProduct(SupplierId,ProductId,IsPrimary) SELECT @supplierId,p,NOT EXISTS(SELECT 1 FROM dbo.CatalogSupplierProduct sp WHERE sp.ProductId=p AND sp.IsPrimary) FROM unnest(@productIds) p ON CONFLICT(SupplierId,ProductId) DO NOTHING",new{supplierId,productIds},tx,cancellationToken:ct));
        await tx.CommitAsync(ct);return (await ReadSuppliersAsync(db,[supplierId],ct)).Single();
    }
    private static bool InvalidFinanceText(string? text,int max)=>text?.Length>max||text?.Contains('\0')==true;
    private static void SupplierDocumentKind(string kind)
    {if(kind is not ("business-license" or "tax-registration" or "production-license" or "inspection-report"))throw new SupplierOperationException("不支持的资质材料类型。",400);}
    public async Task<bool> DeleteSupplierAsync(long id,long revision,CancellationToken ct)
    {
        await using var db=await OpenSuppliersAsync(ct);await using var tx=await db.BeginTransactionAsync(ct);
        var current=await db.ExecuteScalarAsync<long?>(new CommandDefinition("SELECT Revision FROM dbo.CatalogSupplier WHERE Id=@id FOR UPDATE",new{id},tx,cancellationToken:ct));
        if(!current.HasValue)return false;
        if(current!=revision)throw new SupplierOperationException("供货商已被修改，请刷新后确认再删除。",409);
        if(await db.ExecuteScalarAsync<bool>(new CommandDefinition(
            "SELECT EXISTS(SELECT 1 FROM dbo.PurchaseOrder WHERE SupplierId=@id)",new{id},tx,cancellationToken:ct)))
            throw new ShopOperationException("供货商已被采购单引用，无法删除。",409,"supplier_in_use");
        await db.ExecuteAsync(new CommandDefinition("""
            DELETE FROM dbo.CatalogSupplierDocument WHERE SupplierId=@id;
            DELETE FROM dbo.CatalogSupplierProduct WHERE SupplierId=@id;
            DELETE FROM dbo.CatalogSupplier WHERE Id=@id;
            """,new{id},tx,cancellationToken:ct));
        await tx.CommitAsync(ct);return true;
    }
    public async Task<SupplierDocumentUpdate> UploadSupplierDocumentAsync(long id,string kind,long revision,string fileName,Stream content,CancellationToken ct)
    {
        SupplierDocumentKind(kind);fileName=fileName.Replace('\\','/').Split('/').Last().Trim();
        if(fileName.Length is <1 or >200||fileName.Any(char.IsControl))throw new SupplierOperationException("文件名无效，最多 200 字。",400);
        using var output=new MemoryStream();var buffer=new byte[81920];int read;
        while((read=await content.ReadAsync(buffer,ct))>0){if(output.Length+read>10*1024*1024)throw new SupplierOperationException("每份资质材料最多 10 MB。",413);await output.WriteAsync(buffer.AsMemory(0,read),ct);}
        var bytes=output.ToArray();var mime=bytes.Length>=8&&bytes.AsSpan(0,5).SequenceEqual("%PDF-"u8)?"application/pdf":bytes.Length>=8&&bytes.AsSpan(0,8).SequenceEqual(new byte[]{137,80,78,71,13,10,26,10})?"image/png":bytes.Length>=3&&bytes[0]==255&&bytes[1]==216&&bytes[2]==255?"image/jpeg":bytes.Length>=12&&bytes.AsSpan(0,4).SequenceEqual("RIFF"u8)&&bytes.AsSpan(8,4).SequenceEqual("WEBP"u8)?"image/webp":null;
        if(mime is null)throw new SupplierOperationException("资质材料仅支持 PDF、JPEG、PNG 或 WebP。",400);
        await using var db=await OpenSuppliersAsync(ct);await using var tx=await db.BeginTransactionAsync(ct);
        var current=await db.ExecuteScalarAsync<long?>(new CommandDefinition("SELECT Revision FROM dbo.CatalogSupplier WHERE Id=@id FOR UPDATE",new{id},tx,cancellationToken:ct));
        if(!current.HasValue)throw new SupplierOperationException("供货商不存在。",404);
        if(current!=revision)throw new SupplierOperationException("供货商已被修改，请刷新后再上传。",409);
        var document=await db.QuerySingleAsync<SupplierDocumentInfo>(new CommandDefinition("""
            INSERT INTO dbo.CatalogSupplierDocument(SupplierId,Kind,FileName,ContentType,Data) VALUES(@id,@kind,@fileName,@mime,@bytes)
            ON CONFLICT(SupplierId,Kind) DO UPDATE SET FileName=EXCLUDED.FileName,ContentType=EXCLUDED.ContentType,Data=EXCLUDED.Data,UpdatedOnUtc=CURRENT_TIMESTAMP
            RETURNING Kind,FileName,ContentType,octet_length(Data)::bigint Length,UpdatedOnUtc
            """,new{id,kind,fileName,mime,bytes},tx,cancellationToken:ct));
        await db.ExecuteAsync(new CommandDefinition("UPDATE dbo.CatalogSupplier SET Revision=Revision+1,UpdatedOnUtc=CURRENT_TIMESTAMP WHERE Id=@id",new{id},tx,cancellationToken:ct));
        await tx.CommitAsync(ct);return new(revision+1,document);
    }
    public async Task<SupplierFile?> GetSupplierDocumentAsync(long id,string kind,CancellationToken ct)
    {SupplierDocumentKind(kind);await using var db=await OpenSuppliersAsync(ct);return await db.QuerySingleOrDefaultAsync<SupplierFile>(new CommandDefinition("SELECT Data,FileName,ContentType FROM dbo.CatalogSupplierDocument WHERE SupplierId=@id AND Kind=@kind",new{id,kind},cancellationToken:ct));}
    private sealed record SupplierProductRow(long SupplierId,int Id,string Name);
    private sealed record SupplierDocumentRow(long SupplierId,string Kind,string FileName,string ContentType,long Length,DateTime UpdatedOnUtc);
    private sealed record SupplierRow(long Id,string Name,string Contact,string Phone,string BusinessLicense,string TaxRegistration,string ProductionLicense,string InspectionReport,string CustomerReviews,long Revision,DateTime UpdatedOnUtc,string? TaxId,string? BankName,string? BankAccount,int PaymentTermsDays,decimal CreditLimit,string? Address,string? Email,bool IsActive);
}

public static class ShopSupplierEndpoints
{
    public static async ValueTask<object?> ProductFilterAsync(EndpointFilterInvocationContext invocation,EndpointFilterDelegate next)
    {
        try{return await next(invocation);}
        catch(ShopOperationException ex){return Results.Problem(ex.Message,statusCode:ex.StatusCode,type:ex.Type);}
        catch(SupplierOperationException ex){return Results.Problem(ex.Message,statusCode:ex.StatusCode);}
        catch(ArgumentException ex){return Results.Problem(ex.Message,statusCode:400);}
    }
    public static void MapShopSuppliers(this WebApplication app)
    {
        var routes=app.MapGroup("/api/catalog/suppliers").RequireAuthorization();
        routes.AddEndpointFilter(async(invocation,next)=>
        {
            var c=invocation.HttpContext;var repository=c.RequestServices.GetRequiredService<ShopCatalogRepository>();var auth=c.RequestServices.GetRequiredService<IAuthorizationService>();
            if(!(await auth.AuthorizeAsync(c.User,await repository.GetOwnershipAsync(c.RequestAborted),OwnershipRequirement.Shop)).Succeeded)return Results.Forbid();
            return await next(invocation);
        });
        routes.MapSupplierOperations(c=>c.RequestServices.GetRequiredService<ShopCatalogRepository>());
    }
    public static void MapSupplierOperations(this RouteGroupBuilder routes,Func<HttpContext,ShopCatalogRepository> repository)
    {
        routes.AddEndpointFilter(async(invocation,next)=>
        {
            invocation.HttpContext.Response.Headers.CacheControl="no-store";invocation.HttpContext.Response.Headers["X-Content-Type-Options"]="nosniff";
            try{return await next(invocation);}
            catch(ShopOperationException ex){return Results.Problem(ex.Message,statusCode:ex.StatusCode,type:ex.Type);}
            catch(SupplierOperationException ex){return Results.Problem(ex.Message,statusCode:ex.StatusCode);}
        });
        routes.MapGet("",async(HttpContext c,CancellationToken ct,string? search=null,int pageIndex=0,int pageSize=20)=>Results.Ok(await repository(c).GetSuppliersAsync(search,pageIndex,pageSize,ct)));
        routes.MapGet("/options",async(HttpContext c,CancellationToken ct)=>Results.Ok(await repository(c).GetSupplierOptionsAsync(ct)));
        routes.MapGet("/{id:long}",async(long id,HttpContext c,CancellationToken ct)=>await repository(c).GetSupplierAsync(id,ct) is {} item?Results.Ok(item):Results.NotFound());
        routes.MapPost("",async(SaveSupplier request,HttpContext c,CancellationToken ct)=>Results.Ok(await repository(c).SaveSupplierAsync(null,request,ct)));
        routes.MapPut("/{id:long}",async(long id,SaveSupplier request,HttpContext c,CancellationToken ct)=>Results.Ok(await repository(c).SaveSupplierAsync(id,request,ct)));
        routes.MapDelete("/{id:long}",async(long id,long? revision,HttpContext c,CancellationToken ct)=>
        {
            if(!revision.HasValue)return Results.Problem("请刷新供货商资料后确认删除。",statusCode:400);
            return await repository(c).DeleteSupplierAsync(id,revision.Value,ct)?Results.NoContent():Results.NotFound();
        });
        routes.MapPut("/{id:long}/documents/{kind}",async(long id,string kind,HttpContext c,CancellationToken ct)=>
        {
            if(!long.TryParse(c.Request.Headers["X-Supplier-Revision"],out var revision))return Results.Problem("请刷新供货商资料后再上传。",statusCode:400);
            var name=c.Request.Headers["X-File-Name"].ToString();try{name=Uri.UnescapeDataString(name);}catch(UriFormatException){return Results.Problem("文件名无效。",statusCode:400);}
            return Results.Ok(await repository(c).UploadSupplierDocumentAsync(id,kind,revision,name,c.Request.Body,ct));
        });
        routes.MapGet("/{id:long}/documents/{kind}",async(long id,string kind,HttpContext c,CancellationToken ct)=>
            await repository(c).GetSupplierDocumentAsync(id,kind,ct) is {} file?Results.File(file.Data,file.ContentType,fileDownloadName:file.FileName):Results.NotFound());
    }
}
