namespace eShop.PlatformAdmin.API;

public sealed record ShopApplicationIssue(string Field,string Code,string Message,string Severity="error");
public sealed record ShopApplicationCheckRequest(ShopApplicationDraftData Data,bool HasSignature=false,bool HasSignedFile=false,bool CheckFiles=false,long? DraftRevision=null);
public sealed record ShopApplicationCheckResult(List<ShopApplicationIssue> Issues);
