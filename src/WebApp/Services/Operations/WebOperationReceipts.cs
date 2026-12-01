using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using eShop.WebApp.Services.Workspace;
using Microsoft.AspNetCore.DataProtection;

namespace eShop.WebApp.Services.Operations;
public sealed class WebOperationReceipts(IConfiguration configuration,IDataProtectionProvider protection)
{
    private readonly IDataProtector protector=protection.CreateProtector("eShop.WebApp.BusinessReceipts.v1");
    private readonly string root=Path.GetFullPath(configuration["WebOperations:ReceiptRoot"]??Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),"eShop","web-business-receipts"));
    private sealed record Entry(string Hash,string State,string? Result=null,int? Status=null,string? Error=null);
    // Only callers that have validated the protected account/shop intent may inspect its outcome.
    public async Task<string?> State(WebOperationIntent intent){
        var path=Path.Combine(root,Hash(intent.Subject+":"+intent.ShopId+":"+intent.RequestKey)+".receipt");
        if(!File.Exists(path))return null;
        try{
            var entry=JsonSerializer.Deserialize<Entry>(protector.Unprotect(await File.ReadAllTextAsync(path)));
            var expected=Hash(intent.Module+"|"+intent.Action+"|"+intent.Id+"|"+intent.Body+"|"+JsonSerializer.Serialize(intent.Filters));
            return entry?.Hash==expected?entry.State:"Unknown";
        }catch(Exception e)when(e is IOException or CryptographicException or JsonException){return "Unknown";}
    }
    public async Task<JsonNode?> Dispatch(WebOperationIntent intent,WebOperationAction action,Func<Task<JsonNode?>> send){
        Directory.CreateDirectory(root);
        var id=Hash(intent.Subject+":"+intent.ShopId+":"+intent.RequestKey);var path=Path.Combine(root,id+".receipt");FileStream gate;
        try{gate=new FileStream(Path.Combine(root,id+".lock"),FileMode.OpenOrCreate,FileAccess.ReadWrite,FileShare.None,1,FileOptions.DeleteOnClose);}
        catch(IOException){throw new WebWorkspaceException(HttpStatusCode.Conflict,"本次操作正在处理，请稍后核对结果。");}
        using(gate){
            var hash=Hash(intent.Module+"|"+intent.Action+"|"+intent.Id+"|"+intent.Body+"|"+JsonSerializer.Serialize(intent.Filters));
            Entry? previous=null;
            if(File.Exists(path)){
                try{previous=JsonSerializer.Deserialize<Entry>(protector.Unprotect(await File.ReadAllTextAsync(path)));}
                catch(Exception e)when(e is IOException or CryptographicException or JsonException){throw new WebWorkspaceException(HttpStatusCode.Conflict,"本次处理记录不能核验，请先检查业务记录，不重复提交。");}
                if(previous is null||previous.Hash!=hash)throw new WebWorkspaceException(HttpStatusCode.Conflict,"请求编号已用于不同内容，请重新打开业务表单。");
                if(previous.State=="Completed")return previous.Result is null?null:JsonNode.Parse(previous.Result);
                if(previous.State=="Rejected")throw new WebWorkspaceException((HttpStatusCode)(previous.Status??409),previous.Error??"本次请求未通过后端检查。");
                if(!action.ReplaySafe)throw new WebWorkspaceException(HttpStatusCode.Conflict,"上次请求的结果待核对。请先查询业务记录，本次不重复发送。");
            }
            await Save(new(hash,"Sending"));
            try{var result=await send();await Save(new(hash,"Completed",result?.ToJsonString()));return result;}
            catch(WebWorkspaceException e){await Save(new(hash,(int)e.Status>=500?"Unknown":"Rejected",Status:(int)e.Status,Error:e.Message));throw;}
            catch{await Save(new(hash,"Unknown"));throw;}
            async Task Save(Entry entry){
                var temporary=Path.Combine(root,id+"."+Guid.NewGuid().ToString("N")+".tmp");
                try{await File.WriteAllTextAsync(temporary,protector.Protect(JsonSerializer.Serialize(entry)));File.Move(temporary,path,true);}
                finally{if(File.Exists(temporary))File.Delete(temporary);}
            }
        }
    }
    private static string Hash(string value)=>Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(value)));
}
