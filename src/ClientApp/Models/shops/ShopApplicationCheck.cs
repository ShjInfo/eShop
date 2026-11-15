namespace eShop.ClientApp.Models.Shops;

public sealed record ShopApplicationIssue(string Field,string Code,string Message,string Severity="error")
{
    public string DisplayText=>(Severity=="warning" ? "提示：" : "需修改：")+Message;
}
public sealed record ShopApplicationCheckRequest(ShopApplicationDraftData Data,bool HasSignature=false,bool HasSignedFile=false,bool CheckFiles=false,long? DraftRevision=null);
public sealed record ShopApplicationCheckResult(List<ShopApplicationIssue> Issues);
public sealed class ShopApplicationValidationException(List<ShopApplicationIssue> issues) : Exception(string.Join("\n",issues.Where(x=>x.Severity=="error").Select(x=>x.Message)))
{
    public List<ShopApplicationIssue> Issues { get; }=issues;
}
