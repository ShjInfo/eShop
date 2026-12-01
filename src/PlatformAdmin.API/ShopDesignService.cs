using System.Security.Claims;
using System.Text.Json;
using Dapper;
using eShop.Shop.API;
using eShop.ShopDesign;
using Npgsql;

namespace eShop.PlatformAdmin.API;
internal sealed class ShopDesignService(IConfiguration config,PlatformAdminRepository platform,HostedShopRuntime runtime,ShopDesignProvider provider)
{
    internal const string Columns="id,kind,product_id ProductId,brief,state,message,created_at CreatedAt,model,price_version PriceVersion,reserved_cost EstimatedCost,actual_cost ActualCost,image_count ImageCount,rules_version RulesVersion,rules_hash RulesHash";
    internal sealed class Row{
        public Guid Id{get;set;}public string Kind{get;set;}="";public int ProductId{get;set;}public string Brief{get;set;}="";public string State{get;set;}="";public string? Message{get;set;}public DateTime CreatedAt{get;set;}public string Model{get;set;}="";public string PriceVersion{get;set;}="";public decimal EstimatedCost{get;set;}public decimal? ActualCost{get;set;}public int? ImageCount{get;set;}public string RulesVersion{get;set;}="";public string RulesHash{get;set;}="";
        internal ShopDesignDraft View()=>new(Id,Kind,ProductId,Brief,State,Message,new DateTimeOffset(DateTime.SpecifyKind(CreatedAt,DateTimeKind.Utc)),Model,PriceVersion,EstimatedCost,ActualCost,ImageCount,RulesVersion,RulesHash);
    }
    internal async Task<ShopCatalogRepository> Authorize(int shop,Guid actor,CancellationToken ct){
        var ownership=await platform.GetShopOwnershipAsync(shop,ct);
        if(!ownership.Active||ownership.OwnerPersonGuid!=actor)throw new ShopRegistrationException("仅本店有效店主可使用设计室。",403);
        return await runtime.OpenAsync(shop,ct);
    }
    internal ShopDesignConfig Status(){
        var rules=ShopDesignRules.Read();
        try{var settings=provider.Settings();return new(settings is not null,settings is null?"平台尚未开通图像服务，当前可查看设计规则与已保存草稿。":"每次生成一张草稿；确认使用前请核对商品外观、文字、价格和活动期限。","千问",settings?.Model??"qwen-image-3.0",settings?.PriceVersion??"未配置",settings?.Rate,"CNY",rules.Version,rules.Hash);}
        catch(InvalidOperationException){return new(false,"平台图像服务配置待核对，请联系平台维护。","千问","未就绪","未配置",null,"CNY",rules.Version,rules.Hash);}
    }
    private NpgsqlConnection Database()=>new(config.GetConnectionString("platformdb"));
    private static string BusinessHash(string json){var data=System.Text.Json.Nodes.JsonNode.Parse(json)!.AsObject();data.Remove("PhotoHash");data["Facts"]?.AsObject().Remove("Published");return ShopDesignRules.Hash(data.ToJsonString());}
    internal async Task<ShopDesignSnapshot> ValidatePublish(int shop,ShopDesignDraft draft,Guid actor,CancellationToken ct){
        var current=await Facts(shop,new(draft.Id,draft.Kind,draft.ProductId,draft.Brief,true),actor,ct);
        await using var db=Database();var original=await db.QuerySingleOrDefaultAsync<string>(new CommandDefinition("SELECT facts_hash FROM dbo.shop_design_draft WHERE shop_id=@shop AND id=@id AND state='Ready'",new{shop,id=draft.Id},cancellationToken:ct));
        if(original is null||original!=BusinessHash(current.Json))throw new ShopRegistrationException("店铺或商品事实已变化，请重新生成并核对，不能使用旧价格或旧活动草稿。",409);
        var snapshot=await db.QuerySingleAsync<string>(new CommandDefinition("SELECT snapshot FROM dbo.shop_design_draft WHERE shop_id=@shop AND id=@id",new{shop,id=draft.Id},cancellationToken:ct));return JsonSerializer.Deserialize<ShopDesignSnapshot>(snapshot)!;
    }
    internal async Task<ShopDesignDraft[]> List(int shop,CancellationToken ct){await using var db=Database();return(await db.QueryAsync<Row>(new CommandDefinition($"SELECT {Columns} FROM dbo.shop_design_draft WHERE shop_id=@shop ORDER BY created_at DESC LIMIT 40",new{shop},cancellationToken:ct))).Select(r=>r.View()).ToArray();}
    internal async Task<ShopDesignImage?> DraftImage(int shop,Guid id,CancellationToken ct){await using var db=Database();return await db.QuerySingleOrDefaultAsync<ShopDesignImage>(new CommandDefinition("SELECT image Bytes,mime_type MimeType FROM dbo.shop_design_draft WHERE shop_id=@shop AND id=@id AND state='Ready'",new{shop,id},cancellationToken:ct));}
    private sealed record Context(string Json,byte[]? Photo,ShopDesignSnapshot Snapshot);
    private async Task<Context> Facts(int shop,ShopDesignRequest input,Guid actor,CancellationToken ct){
        var catalog=await Authorize(shop,actor,ct);var store=await catalog.GetShopAsync(ct)??throw new ShopRegistrationException("店铺未就绪。",409);
        ShopCatalogItem? product=null;byte[]? photo=null;
        if(input.ProductId>0){product=await catalog.GetItemAsync(input.ProductId,ct,true)??throw new ShopRegistrationException("请选择本店有效商品。",404);
            if((await catalog.GetGalleryAsync(input.ProductId,ct,true)).Count>0&&await catalog.GetImageAsync(input.ProductId,ct) is {} file){var info=new FileInfo(file.Path);if(info.Length>4194304)throw new ShopRegistrationException("商品原图超过4MB，请先压缩后上传。",400);photo=ShopDesignProvider.Normalize(await File.ReadAllBytesAsync(file.Path,ct)).Bytes;}
        }
        if(input.Kind=="product"&&photo is null)throw new ShopRegistrationException("请先为本店商品上传真实原图，再进行 AI 辅助设计。",400);
        var snapshot=new ShopDesignSnapshot(store.Name,store.DefaultCurrencyCode,input.ProductId,product?.ProductKey??Guid.Empty,product?.Name,product?.Description,product?.Price,product?.Published,product?.Variants?.Offer is {} offer?JsonSerializer.Serialize(offer):null);
        var facts=JsonSerializer.Serialize(new{Facts=snapshot,Kind=input.Kind,PhotoHash=photo is null?null:Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(photo))});
        return new(facts,photo,snapshot);
    }
    internal async Task<ShopDesignDraft> Queue(int shop,Guid actor,ShopDesignRequest input,CancellationToken ct){
        if(input.RequestId==Guid.Empty||!ShopDesignKinds.Valid(input.Kind)||input.ProductId<0||((input.Kind is "product" or "promotion")!=(input.ProductId>0))||!input.Consent||string.IsNullOrWhiteSpace(input.Brief)||input.Brief.Length>1200||input.Brief.Any(c=>char.IsControl(c)&&c is not('\r' or '\n')))throw new ShopRegistrationException("请选择设计类型和本店商品，填写不超过1200字需求，并确认发送范围。",400);
        var rules=ShopDesignRules.Read();var settings=provider.Settings()??throw new ShopRegistrationException("平台尚未开通图像服务。",503);
        var facts=await Facts(shop,input,actor,ct);var hash=ShopDesignRules.Hash(JsonSerializer.Serialize(input));var contextHash=ShopDesignRules.Hash(facts.Json);
        await using var db=Database();await db.OpenAsync(ct);await using var tx=await db.BeginTransactionAsync(ct);
        await db.ExecuteAsync(new CommandDefinition("SELECT pg_advisory_xact_lock(751028945,@shop)",new{shop},tx,cancellationToken:ct));
        var existing=await db.QuerySingleOrDefaultAsync<string>(new CommandDefinition("SELECT request_hash FROM dbo.shop_design_draft WHERE shop_id=@shop AND id=@id",new{shop,id=input.RequestId},tx,cancellationToken:ct));
        if(existing is not null){if(existing!=hash)throw new ShopRegistrationException("请求编号已用于其他设计，请重新打开设计室。",409);var previous=await db.QuerySingleAsync<Row>(new CommandDefinition($"SELECT {Columns} FROM dbo.shop_design_draft WHERE shop_id=@shop AND id=@id",new{shop,id=input.RequestId},tx,cancellationToken:ct));await tx.CommitAsync(ct);return previous.View();}
        var stored=await db.ExecuteScalarAsync<long>(new CommandDefinition("SELECT coalesce(sum(octet_length(image)),0) FROM dbo.shop_design_draft WHERE shop_id=@shop",new{shop},tx,cancellationToken:ct));
        if(stored>=64L*1024*1024||await db.ExecuteScalarAsync<int>(new CommandDefinition("SELECT count(*) FROM dbo.shop_design_draft WHERE shop_id=@shop",new{shop},tx,cancellationToken:ct))>=200)throw new ShopRegistrationException("本店设计草稿空间已满，请联系平台整理历史素材。",409);
        var reserved=await db.ExecuteScalarAsync<decimal>(new CommandDefinition("SELECT coalesce(sum(reserved_cost),0) FROM dbo.shop_design_draft WHERE shop_id=@shop AND created_at>=date_trunc('day',now() AT TIME ZONE 'Asia/Shanghai') AT TIME ZONE 'Asia/Shanghai'",new{shop},tx,cancellationToken:ct));
        if(reserved+settings.Cost(facts.Photo is not null)>settings.DailyBudget)throw new ShopRegistrationException("本店今日图像生成预算已用完，请明日再试。",429);
        if(await db.ExecuteScalarAsync<int>(new CommandDefinition("SELECT count(*) FROM dbo.shop_design_draft WHERE shop_id=@shop AND state IN('Queued','Running')",new{shop},tx,cancellationToken:ct))>=3)throw new ShopRegistrationException("本店已有设计正在生成，请稍后再提交。",429);
        await db.ExecuteAsync(new CommandDefinition("""
            INSERT INTO dbo.shop_design_draft(shop_id,id,actor,kind,product_id,brief,request_hash,state,rules_version,rules_hash,context_hash,facts_hash,snapshot,provider,model,price_version,reserved_cost)
            VALUES(@shop,@id,@actor,@kind,@product,@brief,@hash,'Queued',@version,@ruleHash,@contextHash,@factsHash,@snapshot,'Qwen',@model,@price,@rate)
            """,new{shop,id=input.RequestId,actor,kind=input.Kind,product=input.ProductId,brief=input.Brief,hash,version=rules.Version,ruleHash=rules.Hash,contextHash,factsHash=BusinessHash(facts.Json),snapshot=JsonSerializer.Serialize(facts.Snapshot),model=settings.Model,price=settings.PriceVersion,rate=settings.Cost(facts.Photo is not null)},tx,cancellationToken:ct));
        var row=await db.QuerySingleAsync<Row>(new CommandDefinition($"SELECT {Columns} FROM dbo.shop_design_draft WHERE shop_id=@shop AND id=@id",new{shop,id=input.RequestId},tx,cancellationToken:ct));await tx.CommitAsync(ct);return row.View();
    }
    private sealed record Pending(int ShopId,Guid Id,Guid Actor,string Kind,int ProductId,string Brief,string ContextHash,string RulesHash,string Model,string PriceVersion,decimal ReservedCost);
    internal async Task<bool> ProcessOne(CancellationToken ct){
        await using var db=Database();
        await db.ExecuteAsync(new CommandDefinition("UPDATE dbo.shop_design_draft SET state='NeedsReconciliation',message='任务中断，须核对服务商记录；不会自动重复生成。',updated_at=now() WHERE state='Running' AND updated_at<now()-interval '10 minutes'",cancellationToken:ct));
        var job=await db.QuerySingleOrDefaultAsync<Pending>(new CommandDefinition("""
            UPDATE dbo.shop_design_draft d SET state='Running',updated_at=now()
            WHERE (shop_id,id)=(SELECT shop_id,id FROM dbo.shop_design_draft WHERE state='Queued' ORDER BY created_at LIMIT 1 FOR UPDATE SKIP LOCKED)
            RETURNING shop_id ShopId,id,actor,kind,product_id ProductId,brief,context_hash ContextHash,rules_hash RulesHash,model,price_version PriceVersion,reserved_cost ReservedCost
            """,cancellationToken:ct));
        if(job is null)return false;
        var sent=false;
        try{
            var settings=provider.Settings()??throw new InvalidOperationException();var rules=ShopDesignRules.Read();
            if(settings.Model!=job.Model||settings.PriceVersion!=job.PriceVersion||rules.Hash!=job.RulesHash)throw new InvalidOperationException();
            var input=new ShopDesignRequest(job.Id,job.Kind,job.ProductId,job.Brief,true);var facts=await Facts(job.ShopId,input,job.Actor,ct);
            if(settings.Cost(facts.Photo is not null)!=job.ReservedCost||ShopDesignRules.Hash(facts.Json)!=job.ContextHash)throw new InvalidOperationException();
            var prompt=ShopDesignImagePrompt.Build(rules,job.Kind,facts.Snapshot,job.Brief);
            sent=true;var reply=await provider.GenerateAsync(settings,prompt,facts.Photo,ct,job.Kind,rules.NegativePrompt);
            await db.ExecuteAsync(new CommandDefinition("UPDATE dbo.shop_design_draft SET state='Ready',image=@bytes,mime_type=@mime,image_count=@count,actual_cost=@cost,provider_usage=CAST(@usage AS jsonb),updated_at=now() WHERE shop_id=@shop AND id=@id AND state='Running'",new{bytes=reply.Image.Bytes,mime=reply.Image.MimeType,count=reply.Count,cost=settings.Rate*reply.Count+settings.InputRate*reply.InputCount,usage=reply.Usage,shop=job.ShopId,id=job.Id},cancellationToken:CancellationToken.None));
        }catch(Exception e)when(e is not OutOfMemoryException){
            await db.ExecuteAsync(new CommandDefinition("UPDATE dbo.shop_design_draft SET state=@state,message=@message,updated_at=now() WHERE shop_id=@shop AND id=@id AND state='Running'",new{state=sent?"NeedsReconciliation":"Failed",message=sent?"未取得可完整核实的生成结果，请核对服务商记录；不会自动重复调用或计费。":"店铺、商品、规则或服务配置已变化，尚未调用图像模型，请刷新后重新提交。",shop=job.ShopId,id=job.Id},cancellationToken:CancellationToken.None));
        }
        return true;
    }
}
internal sealed class ShopDesignWorker(IServiceScopeFactory scopes,ILogger<ShopDesignWorker> logger):BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken){
        while(!stoppingToken.IsCancellationRequested){
            try{using var scope=scopes.CreateScope();if(await scope.ServiceProvider.GetRequiredService<ShopDesignService>().ProcessOne(stoppingToken))continue;}
            catch(OperationCanceledException)when(stoppingToken.IsCancellationRequested){break;}
            catch(Exception){logger.LogWarning("Design worker temporarily unavailable; queued jobs retained.");}
            try{await Task.Delay(TimeSpan.FromSeconds(3),stoppingToken);}catch(OperationCanceledException){break;}
        }
    }
}
