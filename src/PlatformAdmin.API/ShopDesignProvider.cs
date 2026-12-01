using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using eShop.ShopDesign;
using SkiaSharp;

namespace eShop.PlatformAdmin.API;
internal sealed record DesignRules(string Version,string Hash,string Text,IReadOnlyDictionary<string,string> ImageInstructions,string NegativePrompt);
internal static class ShopDesignRules
{
    internal static DesignRules Read(){
        using var stream=typeof(ShopDesignRules).Assembly.GetManifestResourceStream("PlatformAdmin.API.AiRules.shop-design.rules.json")??throw new InvalidOperationException("设计规则缺失。");
        using var reader=new StreamReader(stream);return Parse(reader.ReadToEnd());
    }
    internal static DesignRules Parse(string json){
        using var doc=JsonDocument.Parse(json);var root=doc.RootElement;
        if(root.GetProperty("schemaVersion").GetInt32()!=1)throw new InvalidOperationException("设计规则格式无效。");
        var version=root.GetProperty("version").GetString();var scenes=root.GetProperty("scenes").EnumerateArray().Select(x=>x.GetString()).ToArray();
        var rules=root.GetProperty("rules").EnumerateArray().Select(x=>(Id:x.GetProperty("id").GetString(),Text:x.GetProperty("text").GetString())).ToArray();
        if(string.IsNullOrWhiteSpace(version)||scenes.Length!=4||new[]{"product","logo","promotion","leaflet"}.Any(s=>!scenes.Contains(s))||rules.Length is <1 or >32||rules.Any(r=>string.IsNullOrWhiteSpace(r.Id)||string.IsNullOrWhiteSpace(r.Text)||r.Text.Length>4000)||rules.Select(r=>r.Id).Distinct().Count()!=rules.Length||new[]{"SCOPE","PRODUCT","FACTS","BRAND","DRAFT","RESTORE"}.Any(id=>!rules.Any(r=>r.Id==id)))throw new InvalidOperationException("设计规则条目无效。");
        var imageInstructions=root.GetProperty("imageInstructions").EnumerateObject().ToDictionary(p=>p.Name,p=>p.Value.GetString()??"");
        var negative=root.GetProperty("negativePrompt").GetString();
        if(imageInstructions.Count!=4||scenes.Any(s=>s is null||!imageInstructions.TryGetValue(s,out var instruction)||string.IsNullOrWhiteSpace(instruction)||instruction.Length>1200)||string.IsNullOrWhiteSpace(negative)||negative.Length>1000)throw new InvalidOperationException("绘画场景规则缺失或无效。");
        return new(version,Hash(json),string.Join("\n",rules.Select(r=>$"[{r.Id}] {r.Text}")),imageInstructions,negative);
    }
    internal static string Hash(string text)=>Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(text)));
}
internal sealed record DesignProviderReply(ShopDesignImage Image,int Count,string Usage,int InputCount=0);
internal sealed record DesignProviderSettings(string Key,Uri Endpoint,string Model,string PriceVersion,decimal Rate,decimal DailyBudget,decimal InputRate=0){
    internal decimal Cost(bool reference)=>Rate+(reference?InputRate:0);
}
internal sealed class ShopDesignProvider(IConfiguration configuration,IHttpClientFactory clients)
{
    internal DesignProviderSettings? Settings(){
        var section=configuration.GetSection("AiDesign");
        if(!section.GetValue("Enabled",false))return null;
        var key=section["ApiKey"];if(string.IsNullOrWhiteSpace(key))return null;
        if(!Uri.TryCreate(section["Endpoint"],UriKind.Absolute,out var endpoint)||endpoint.Scheme!="https"||endpoint.Port!=443||!string.IsNullOrEmpty(endpoint.UserInfo)||!string.IsNullOrEmpty(endpoint.Query)||!string.IsNullOrEmpty(endpoint.Fragment)||endpoint.AbsolutePath!="/compatible-mode/v1/images/generations"||!(endpoint.Host=="maas.qianwenaiapi.com"||endpoint.Host=="dashscope.aliyuncs.com"||endpoint.Host=="dashscope-intl.aliyuncs.com"||endpoint.Host.EndsWith(".maas.aliyuncs.com",StringComparison.Ordinal)))throw new InvalidOperationException("请配置千问图像服务的官方 HTTPS 地址。");
        var model=section["Model"]??"qwen-image-3.0";
        if(model is not("qwen-image-3.0" or "qwen-image-3.0-pro"))throw new InvalidOperationException("请选择支持 Base64 响应的图像模型。");
        var rate=section.GetValue<decimal?>("PricePerImage");var version=section["PriceVersion"];
        var budget=section.GetValue("DailyBudgetPerShop",5m);
        var inputRate=section.GetValue("PricePerInputImage",0m);
        if(rate is null or <=0||inputRate<0||string.IsNullOrWhiteSpace(version)||budget<rate+inputRate||budget>1000)throw new InvalidOperationException("请核实图像服务的计价版本、单图价格和本店日预算。");
        return new(key,endpoint,model,version,rate.Value,budget,inputRate);
    }
    internal async Task<DesignProviderReply> GenerateAsync(DesignProviderSettings settings,string prompt,byte[]? reference,CancellationToken ct,string kind="product",string? negativePrompt=null){
        var size=kind=="promotion"?"1536x768":kind=="leaflet"?"1024x1536":"1024x1024";
        var body=new Dictionary<string,object>{{"model",settings.Model},{"prompt",prompt},{"n",1},{"size",size},{"response_format","b64_json"},{"prompt_extend",false}};
        if(!string.IsNullOrWhiteSpace(negativePrompt))body["negative_prompt"]=negativePrompt;
        if(reference is not null)body["image"]="data:image/png;base64,"+Convert.ToBase64String(reference);
        using var request=new HttpRequestMessage(HttpMethod.Post,settings.Endpoint){Content=JsonContent.Create(body)};
        request.Headers.Authorization=new AuthenticationHeaderValue("Bearer",settings.Key);
        using var response=await clients.CreateClient("ShopDesignImages").SendAsync(request,HttpCompletionOption.ResponseHeadersRead,ct);
        if(!response.IsSuccessStatusCode)throw new HttpRequestException("图像服务未返回成功结果，请核对用量后再试。",null,response.StatusCode);
        await using var stream=await response.Content.ReadAsStreamAsync(ct);using var buffer=new MemoryStream();var block=new byte[8192];int read;
        while((read=await stream.ReadAsync(block,ct))>0){if(buffer.Length+read>16*1024*1024)throw new InvalidDataException("图像响应过大。");buffer.Write(block,0,read);}
        using var json=JsonDocument.Parse(buffer.ToArray());var root=json.RootElement;
        var usage=root.GetProperty("usage");var count=usage.GetProperty("output_image_count").GetInt32();if(count!=1)throw new InvalidDataException("无法核实生成数量。");
        var inputCount=usage.GetProperty("input_image_count").GetInt32();
        if(inputCount!=(reference is null?0:1))throw new InvalidDataException("无法核实输入图片数量。");
        var data=root.GetProperty("data");if(data.GetArrayLength()!=1)throw new InvalidDataException("图像结果无效。");
        var bytes=Convert.FromBase64String(data[0].GetProperty("b64_json").GetString()!);
        return new(Normalize(bytes),count,usage.GetRawText(),inputCount);
    }
    internal static ShopDesignImage Normalize(byte[] bytes){
        if(bytes.Length is 0 or >8388608)throw new InvalidDataException("图片大小无效。");
        using var codec=SKCodec.Create(new SKMemoryStream(bytes));
        if(codec is null||codec.FrameCount>1||codec.Info.Width is <1 or >4096||codec.Info.Height is <1 or >4096)throw new InvalidDataException("图片尺寸无效。");
        using var bitmap=SKBitmap.Decode(codec);if(bitmap is null)throw new InvalidDataException("图片内容无效。");
        using var image=SKImage.FromBitmap(bitmap);using var encoded=image.Encode(SKEncodedImageFormat.Png,100);
        if(encoded is null||encoded.Size>4194304)throw new InvalidDataException("请使用较小的图片。");
        return new(encoded.ToArray(),"image/png");
    }
}
