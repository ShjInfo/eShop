using Dapper;
using eShop.Platform.Finance;
using eShop.Shop.API;
using Npgsql;

namespace eShop.PlatformAdmin.API;

internal interface IFinancialServiceContext
{
    Task<string> OwnerAsync(int shop,Guid actor,CancellationToken ct);
    Task<FinancialServiceMaterial> MaterialAsync(int shop,Guid voucher,Guid? correction,CancellationToken ct);
    Task<ShopVoucherDocumentUpload> DocumentAsync(int shop,Guid voucher,Guid document,CancellationToken ct);
    Task<string> ReviewAsync(int shop,Guid voucher,Guid correction,Guid actor,FinancialServiceReviewRequest input,CancellationToken ct);
}

internal sealed class FinancialServiceContext(HostedShopRuntime runtime,IShopVoucherCorrectionControl? correctionControl=null):IFinancialServiceContext
{
    private async Task<NpgsqlConnection> OpenAsync(int shop,CancellationToken ct)
    {
        var catalog=await runtime.OpenAsync(shop,ct);
        return await new ShopOperationsRepository(catalog.ConnectionString).OpenAsync(ct);
    }
    public async Task<string> OwnerAsync(int shop,Guid actor,CancellationToken ct)
    {
        await using var db=await OpenAsync(shop,ct);
        if(await ShopStaffAuthorization.GetRoleAsync(db,actor,ct)!="Owner")throw FinancialServices.Denied();
        return await db.ExecuteScalarAsync<string>(new CommandDefinition("SELECT Name FROM dbo.ShopInstance WHERE Id=1",cancellationToken:ct))??"本店";
    }
    public async Task<FinancialServiceMaterial> MaterialAsync(int shop,Guid voucher,Guid? correction,CancellationToken ct)
    {
        await using var db=await OpenAsync(shop,ct);
        var detail=await ShopVouchers.DetailAsync(db,voucher,ct);
        var review=correction is null?null:(await ShopVouchers.CorrectionsAsync(db,voucher,ct)).SingleOrDefault(c=>c.CorrectionKey==correction)
            ??throw new ShopOperationException("更正申请不属于所选凭证。",404,"not_found");
        return new(detail,review);
    }
    public async Task<ShopVoucherDocumentUpload> DocumentAsync(int shop,Guid voucher,Guid document,CancellationToken ct)
    {
        await using var db=await OpenAsync(shop,ct);
        return await ShopVouchers.DocumentAsync(db,voucher,document,ct);
    }
    public async Task<string> ReviewAsync(int shop,Guid voucher,Guid correction,Guid actor,FinancialServiceReviewRequest input,CancellationToken ct)
    {
        await using var db=await OpenAsync(shop,ct);
        var current=(await ShopVouchers.CorrectionsAsync(db,voucher,ct)).SingleOrDefault(c=>c.CorrectionKey==correction)
            ??throw new ShopOperationException("更正申请不属于授权凭证。",404,"not_found");
        if(current.SubmittedBy==actor)throw FinancialServices.Denied("申请人不能自行复核。");
        // Recover a retried cross-database acknowledgement without performing the business review twice.
        if(current.ReviewedBy==actor&&current.ReviewNote==input.Note&&current.State==(input.Approve?"Approved":"Rejected"))
        {
            if(correctionControl is not null)await correctionControl.AuditAsync(db,null,actor,input.Approve?"Approve":"Reject",current,"Committed",ct);
            return current.State;
        }
        return (await ShopVouchers.ReviewCorrectionAsync(db,actor,correction,new(input.CorrectionVersion,input.Approve,input.Note),ct,correctionControl,advisorReview:true)).State;
    }
}
