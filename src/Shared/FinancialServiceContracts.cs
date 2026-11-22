namespace eShop.Platform.Finance;

public sealed record FinancialAdvisor(Guid PersonId,string Name,string Specialty,bool Active);
public sealed record FinancialAdvisorRegistration(string Username,string Name,string Specialty,bool Active);
public sealed record FinancialServiceCreate(Guid Id,string Subject,string Question,Guid? VoucherKey=null,Guid? CorrectionKey=null);
public sealed record FinancialServiceGrantRequest(long Version,Guid AdvisorId,bool ReadVoucher,Guid[] DocumentKeys,bool AllowReview,DateTimeOffset ExpiresAt);
public sealed record FinancialServiceVersion(long Version);
public sealed record FinancialServiceAdviceRequest(long Version,string Text);
public sealed record FinancialServiceReviewRequest(long Version,long CorrectionVersion,bool Approve,string Note);
public sealed record FinancialServiceGrant(Guid AdvisorId,string AdvisorName,bool ReadVoucher,Guid[] DocumentKeys,bool AllowReview,DateTimeOffset ExpiresAt);
public sealed record FinancialServiceAdvice(Guid AuthorId,string AuthorName,string Text,DateTimeOffset CreatedAt);
public sealed record FinancialServiceEvent(string Action,Guid ActorId,string Detail,DateTimeOffset CreatedAt);
public sealed record FinancialServiceCase(Guid Id,int ShopId,string ShopName,Guid OwnerId,string Subject,string Question,
    Guid? VoucherKey,Guid? CorrectionKey,long Version,string State,DateTimeOffset CreatedAt,FinancialServiceGrant? Grant,
    FinancialServiceAdvice[] Advice,FinancialServiceEvent[] Events,string? ReviewResult=null);
public sealed record FinancialServiceMaterial(eShop.Shop.API.ShopVoucherDetail? Voucher,eShop.Shop.API.ShopVoucherCorrection? Correction);
