using System.Buffers.Binary;
using System.Text.Json;
using Tesseract;

namespace eShop.PlatformAdmin.API;

public sealed class ChatImageReader(IConfiguration configuration)
{
    private readonly SemaphoreSlim gate=new(2,2);
    public async Task<string> ReadAsync(MessageAttachmentFile file,CancellationToken ct)
    {
        ValidateImage(file.Content);
        using(var rules=typeof(ChatImageReader).Assembly.GetManifestResourceStream("PlatformAdmin.API.AiRules.chat-address.rules.json")??throw new InvalidOperationException("地址识别规则缺失。"))
        {
            using var doc=await JsonDocument.ParseAsync(rules,cancellationToken:ct);
            if(doc.RootElement.GetProperty("schemaVersion").GetInt32()!=1)throw new ShopRegistrationException("地址识别规则无效，请手工核对。",503);
        }
        return await ReadTextAsync(file.Content, PageSegMode.SingleBlock, ct);
    }

    internal async Task<string> ReadTextAsync(byte[] content, PageSegMode mode, CancellationToken ct)
    {
        ValidateImage(content);
        var data=configuration["ChatOcr:DataPath"]??Path.Combine(AppContext.BaseDirectory,"OcrData");
        if(!File.Exists(Path.Combine(data,"chi_sim.traineddata"))||!File.Exists(Path.Combine(data,"eng.traineddata")))
            throw new ShopRegistrationException("平台本地图片识别语言包未安装，请联系维护人员；可复制文字或手工填写。",503);
        await gate.WaitAsync(ct);
        try
        {
            return await Task.Run(()=>
            {
                // Chinese model includes digits/Latin characters. English-first segmentation can
                // misclassify short Chinese field labels and split a single address into columns.
                using var engine=new TesseractEngine(data,"chi_sim",EngineMode.LstmOnly);
                using var image=Pix.LoadFromMemory(content);using var page=engine.Process(image,mode);
                var text=page.GetText();if(string.IsNullOrWhiteSpace(text)||text.Length>12000)throw new ShopRegistrationException("图片未识别出清晰文字，请换清晰图片或手工填写。",400);
                return text;
            },ct);
        }
        catch(Exception ex)when(ex is TesseractException or DllNotFoundException or BadImageFormatException or IOException)
        {throw new ShopRegistrationException("本地图片识别暂不可用，请换清晰图片或手工填写。",503);}
        finally{gate.Release();}
    }
    internal static void ValidateImage(byte[] bytes)
    {
        if(bytes.Length is <24 or >5*1024*1024)throw new ShopRegistrationException("识别图片须为5MB以内的PNG或JPEG。",400);
        int w=0,h=0;
        if(bytes.AsSpan(0,8).SequenceEqual(new byte[]{137,80,78,71,13,10,26,10}))
        {w=BinaryPrimitives.ReadInt32BigEndian(bytes.AsSpan(16,4));h=BinaryPrimitives.ReadInt32BigEndian(bytes.AsSpan(20,4));}
        else if(bytes[0]==255&&bytes[1]==216)
        {
            var p=2;while(p+9<bytes.Length)
            {
                if(bytes[p++]!=255)break;var kind=bytes[p++];if(kind==255){p--;continue;}if(kind is 216 or 217)continue;
                var length=BinaryPrimitives.ReadUInt16BigEndian(bytes.AsSpan(p,2));if(length<2||p+length>bytes.Length)break;
                if(kind is 192 or 193 or 194){h=BinaryPrimitives.ReadUInt16BigEndian(bytes.AsSpan(p+3,2));w=BinaryPrimitives.ReadUInt16BigEndian(bytes.AsSpan(p+5,2));break;}p+=length;
            }
        }
        if(w<=0||h<=0||w>8000||h>8000||(long)w*h>20000000)throw new ShopRegistrationException("图片格式无效或像素过大，请压缩为清晰的PNG/JPEG后重试。",400);
    }
}
