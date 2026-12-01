using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using eShop.Platform.AI;

namespace eShop.PlatformAdmin.API;

internal sealed record GuidanceModelConfig(string Provider,string Model,string ApiKey,Uri Endpoint,AiPriceSnapshot Price,int MaxOutput);
internal sealed record GuidanceModelReply(string Text,AiTokenUsage Usage,string ActualModel);
internal sealed class AiGuidanceModel(IHttpClientFactory clients,IConfiguration config)
{
    internal GuidanceModelConfig? ReadConfig()
    {
        if(!config.GetValue("AiGuidance:Enabled",false))return null;
        var provider=config["AiGuidance:Provider"]??"Qwen";
        if(provider is not ("Qwen" or "DeepSeek"))throw new InvalidOperationException("AI 服务商配置无效。");
        var section=config.GetSection($"AiGuidance:{provider}");var key=section["ApiKey"];
        if(string.IsNullOrWhiteSpace(key))return null;
        var model=section["Model"]??(provider=="Qwen"?"qwen-flash":"deepseek-flash");
        var url=section["Endpoint"]??(provider=="Qwen"?"https://dashscope.aliyuncs.com/compatible-mode/v1/chat/completions":"https://api.deepseek.com/chat/completions");
        var endpoint=new Uri(url);
        if(endpoint.Scheme!="https"||!string.IsNullOrEmpty(endpoint.UserInfo)||!string.IsNullOrEmpty(endpoint.Query)
            ||!(provider=="Qwen"&&(endpoint.Host=="dashscope.aliyuncs.com"||endpoint.Host.EndsWith(".cn-beijing.maas.aliyuncs.com",StringComparison.Ordinal))
                ||provider=="DeepSeek"&&endpoint.Host=="api.deepseek.com"))throw new InvalidOperationException("AI 地址必须是已允许的服务商 HTTPS 地址。");
        if(model!=(provider=="Qwen"?"qwen-flash":"deepseek-flash")&&
            new[]{"PriceVersion","InputPerMillion","CachePerMillion","OutputPerMillion"}.Any(k=>string.IsNullOrWhiteSpace(section[k])))
            throw new InvalidOperationException("切换模型时须同时配置已核实的计价版本和三项单价。");
        var price=new AiPriceSnapshot(section["PriceVersion"]??(provider=="Qwen"?"qwen-flash-beijing-le128k-2026-11-22":"deepseek-flash-peak-ceiling-2026-11-22"),
            section.GetValue("InputPerMillion",provider=="Qwen"?0.15m:2m),section.GetValue("CachePerMillion",provider=="Qwen"?0.03m:0.04m),section.GetValue("OutputPerMillion",provider=="Qwen"?1.5m:8m));
        if(price.InputPerMillion<0||price.CachePerMillion<0||price.OutputPerMillion<0||price.CachePerMillion>price.InputPerMillion)
            throw new InvalidOperationException("AI 单价配置无效。");
        return new(provider,model,key,endpoint,price,Math.Clamp(config.GetValue("AiGuidance:MaxOutputTokens",600),100,1200));
    }
    internal static decimal Cost(AiTokenUsage usage,AiPriceSnapshot price)
    {
        if(usage.InputTokens<0||usage.OutputTokens<0||usage.CachedInputTokens<0||usage.CachedInputTokens>usage.InputTokens)
            throw new InvalidDataException("模型 Token 用量无效。");
        return decimal.Round(((usage.InputTokens-usage.CachedInputTokens)*price.InputPerMillion+usage.CachedInputTokens*price.CachePerMillion+usage.OutputTokens*price.OutputPerMillion)/1_000_000m,12);
    }
    internal async Task<GuidanceModelReply> CallAsync(GuidanceModelConfig settings,string system,string context,CancellationToken ct)
    {
        var body=new Dictionary<string,object> {
            ["model"]=settings.Model,["messages"]=new[]{new {role="system",content=system},new {role="user",content=context}},
            ["max_tokens"]=settings.MaxOutput,["response_format"]=new {type="json_object"},["stream"]=false
        };
        if(settings.Provider=="Qwen")body["enable_thinking"]=false;
        else body["thinking"]=new {type="disabled"};
        using var request=new HttpRequestMessage(HttpMethod.Post,settings.Endpoint){Content=JsonContent.Create(body)};
        request.Headers.Authorization=new AuthenticationHeaderValue("Bearer",settings.ApiKey);
        using var response=await clients.CreateClient("ShopAiGuidance").SendAsync(request,HttpCompletionOption.ResponseHeadersRead,ct);
        // Do not expose provider bodies, headers or request prompts in logs/errors.
        if(!response.IsSuccessStatusCode)throw new HttpRequestException("模型请求未成功，未取得可核实用量。",null,response.StatusCode);
        const int maxResponseBytes = 128 * 1024;
        if(response.Content.Headers.ContentLength > maxResponseBytes)throw new InvalidDataException("模型响应超过安全大小限制。");
        await using var stream=await response.Content.ReadAsStreamAsync(ct);
        using var buffer = new MemoryStream(); var block = new byte[8192]; int read;
        while((read=await stream.ReadAsync(block,ct))>0)
        {
            if(buffer.Length+read>maxResponseBytes)throw new InvalidDataException("模型响应超过安全大小限制。");
            buffer.Write(block,0,read);
        }
        buffer.Position=0;
        using var json=await JsonDocument.ParseAsync(buffer,new JsonDocumentOptions {MaxDepth=32},ct);
        var root=json.RootElement;
        if(!root.TryGetProperty("usage",out var usage))throw new InvalidDataException("服务商未返回 Token 用量。");
        var input=usage.GetProperty("prompt_tokens").GetInt64();var output=usage.GetProperty("completion_tokens").GetInt64();
        long cached=0;
        if(usage.TryGetProperty("prompt_cache_hit_tokens",out var hit))cached=hit.GetInt64();
        else if(usage.TryGetProperty("prompt_tokens_details",out var detail)&&detail.TryGetProperty("cached_tokens",out var count))cached=count.GetInt64();
        var tokens=new AiTokenUsage(input,cached,output);_ =Cost(tokens,settings.Price);
        // Preserve verified usage even when the answer body is absent or malformed.
        var text="";
        if(root.TryGetProperty("choices",out var choices)&&choices.ValueKind==JsonValueKind.Array&&choices.GetArrayLength()>0&&
            choices[0].TryGetProperty("message",out var message)&&message.ValueKind==JsonValueKind.Object&&
            message.TryGetProperty("content",out var content)&&content.ValueKind==JsonValueKind.String)
            text=content.GetString()??"";
        return new(text,tokens,root.TryGetProperty("model",out var actual)?actual.GetString()??settings.Model:settings.Model);
    }
}
