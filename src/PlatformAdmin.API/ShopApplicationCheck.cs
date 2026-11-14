using Dapper;
using Npgsql;

namespace eShop.PlatformAdmin.API;

public sealed partial class PlatformAdminRepository
{
    public async Task<ShopApplicationCheckResult> CheckApplicationAsync(string subject,ShopApplicationCheckRequest request,CancellationToken ct)
    {
        var issues=CheckApplicationFields(request);
        if(request.Data is not { } data) return new(issues);
        Guid? version=Guid.TryParse(data.AgreementVersion,out var id) ? id : null;
        await using var connection=new NpgsqlConnection(_connectionString);
        var state=await connection.QuerySingleAsync<ApplicationCheckState>(new CommandDefinition("""
            SELECT CAST(CASE WHEN @CategoryId IS NULL OR EXISTS(SELECT 1 FROM dbo.ShopCategory WHERE Id=@CategoryId AND Deleted=false AND Published=true) THEN 1 ELSE 0 END AS boolean) CategoryValid,
                (SELECT CAST(COUNT(*) AS integer) FROM dbo.ShopApplication WHERE ApplicantSubject=@subject AND Status IN (0,1) AND Id<>@RequestId) PendingCount,
                (SELECT Revision FROM dbo.ShopApplicationDraft WHERE ApplicantSubject=@subject) DraftRevision,
                CAST(CASE WHEN EXISTS(SELECT 1 FROM dbo.ShopApplication WHERE ApplicantSubject=@subject AND Id=@RequestId) THEN 1 ELSE 0 END AS boolean) OwnApplicationExists,
                CAST(CASE WHEN @AgreementVersion='template-v1' OR EXISTS(SELECT 1 FROM dbo.ShopAgreementDocument WHERE Id=@version) THEN 1 ELSE 0 END AS boolean) AgreementValid,
                (SELECT CAST(Id AS text) FROM dbo.ShopAgreementDocument ORDER BY Revision DESC LIMIT 1) LatestAgreement;
            """,new {subject,data.CategoryId,data.RequestId,data.AgreementVersion,version},cancellationToken:ct));
        if(!state.CategoryValid) issues.Add(new("CategoryId","category.unavailable","所选店铺分类不存在或已停用，请重新选择。"));
        if(state.PendingCount>0) issues.Add(new("Form","application.pending","您已有待处理的正式申请，请先查看“我的申请”。"));
        if(!state.OwnApplicationExists && request.DraftRevision is long expected && expected!=(state.DraftRevision ?? 0)) issues.Add(new("Form","draft.conflict","后台草稿已有更新，请先保留当前内容，再重新打开申请页核对最新草稿。"));
        if(!string.IsNullOrEmpty(data.AgreementVersion) && !state.AgreementValid) issues.Add(new("AgreementVersion","agreement.missing","所选协议版本不存在，请刷新协议后重新签署。"));
        if(data.AgreementVersion=="template-v1") issues.Add(new("AgreementVersion","agreement.template","当前协议为测试模板，正式协议发布后需重新签署。","warning"));
        if(state.LatestAgreement is not null && state.LatestAgreement!=data.AgreementVersion) issues.Add(new("AgreementVersion","agreement.newer","平台已有新版协议；当前草稿中的原协议和签署资料仍保留，可选择切换新版。","warning"));
        return new(issues);
    }

    public static List<ShopApplicationIssue> CheckApplicationFields(ShopApplicationCheckRequest request)
    {
        List<ShopApplicationIssue> issues=[];
        void Add(string field,string code,string text)=>issues.Add(new(field,code,text));
        void Required(string field,string? value,int max,string label)
        { if(string.IsNullOrWhiteSpace(value)) Add(field,"required",$"请填写{label}。"); else if(value.Trim().Length>max) Add(field,"length",$"{label}最多 {max} 字。"); }
        void Length(string field,string? value,int max,string label){if(value?.Length>max)Add(field,"length",$"{label}最多 {max} 字。");}
        void ValidateFile(string field,Action action){try{action();}catch(ShopRegistrationException e){Add(field,"file.invalid",e.Message);}}
        if(request.Data is not { } data){Add("Form","request.invalid","申请资料为空，请重新打开页面。");return issues;}
        if(data.RequestId==Guid.Empty)Add("Form","request.invalid","申请标识无效，请重新打开申请页。");
        Required("Name",data.Name,400,"店铺名称");Required("ContactName",data.ContactName,200,"联系人");Required("Phone",data.Phone,50,"联系电话");
        if(!string.IsNullOrWhiteSpace(data.Phone) && (data.Phone.Count(char.IsDigit)<5 || data.Phone.Count(char.IsDigit)>20 || data.Phone.Any(c=>!char.IsDigit(c)&&!"+ -()（）".Contains(c))))
            Add("Phone","phone.format","请核对联系电话：应有 5 至 20 位数字，可包含 +、空格、括号和短横线。");
        if(ShopApplicationValidation.ExternalUrlError(data.HostingIndex==1?"self":"platform",data.ExternalUrl) is {} urlError)
            Add("ExternalUrl","url.invalid",urlError);
        if(data.HostingIndex is not (0 or 1)) Add("HostingIndex","required","请选择自有主机或平台服务器承载。");
        Length("Description",data.Description,4000,"店铺简介");Length("Location",data.Location,500,"店铺位置");Length("AgreementVersion",data.AgreementVersion,100,"协议版本");
        if(!ShopApplicationValidation.HasValidCoordinates(data.Latitude,data.Longitude))
            Add("Location","location.coordinates","请在地图上选择有效的店铺位置，不能使用 (0,0)。");
        var signing=data.AgreementSigning;
        var hasSignature=request.HasSignature || signing?.SignaturePng is not null;
        var hasFile=request.HasSignedFile || signing?.SignedFile is not null;
        if(signing is not null && (!string.IsNullOrWhiteSpace(signing.SignerName)||signing.Confirmed||hasSignature||hasFile))
        {
            Required("AgreementSignerName",signing.SignerName,200,"签署人姓名");
            if(!hasSignature&&!hasFile)Add("AgreementFiles","signing.file.required","请手写签名或上传已签署协议；尚未完成也可先保存草稿。");
            if(!signing.Confirmed)Add("AgreementConfirmed","signing.confirmation","请阅读当前版本协议后勾选签署确认。");
            if(string.IsNullOrWhiteSpace(data.AgreementVersion))Add("AgreementVersion","signing.version.required","请先加载需要签署的协议版本。");
        }
        if(request.CheckFiles)
        {
            ValidateFile("Logo",()=>ShopApplicationImageValidation.Validate(data.Logo));
            ValidateFile("BusinessLicense",()=>ShopApplicationImageValidation.Validate(data.BusinessLicense));
            ValidateFile("Storefront",()=>ShopApplicationImageValidation.Validate(data.Storefront));
            if(signing?.SignaturePng is { } signature)
                ValidateFile("AgreementFiles",()=>{if(signature.Length>524288)throw new ShopRegistrationException("签名图片不能超过 512 KB。",400);ShopApplicationImageValidation.Validate(new("signature.png",signature));});
            if(signing?.SignedFile is { } file)ValidateFile("AgreementFiles",()=>ShopAgreementSigningValidation.ValidateSignedFile(file));
        }
        return issues;
    }

    public static ShopApplicationCheckRequest CheckRequest(SubmitShopApplicationRequest request)=>new(
        new(request.Id,request.Name,request.ContactName,request.Phone,request.Description,request.CategoryId,Location:request.Location,Latitude:request.Latitude,Longitude:request.Longitude,
            HostingIndex:request.HostingMode=="platform" ? 0 : request.HostingMode=="self" ? 1 : -1,AgreementVersion:request.AgreementVersion,Logo:request.Logo,BusinessLicense:request.BusinessLicense,Storefront:request.Storefront,AgreementSigning:request.AgreementSigning,ExternalUrl:request.ExternalUrl),
        CheckFiles:true,DraftRevision:request.DraftRevision);

    private sealed class ApplicationCheckState
    {
        public bool CategoryValid{get;set;}
        public int PendingCount{get;set;}
        public long? DraftRevision{get;set;}
        public bool OwnApplicationExists{get;set;}
        public bool AgreementValid{get;set;}
        public string? LatestAgreement{get;set;}
    }
}
