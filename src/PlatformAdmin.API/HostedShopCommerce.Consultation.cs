using Dapper;
using eShop.Shop.API;
using Npgsql;

namespace eShop.PlatformAdmin.API;

internal sealed record ConsultationProviderInput(Guid Worker,string EvidenceReference,DateTimeOffset ApprovedUntil,bool Active);
internal sealed record ConsultationProvider(Guid Worker,Guid ApprovalKey,DateTime ApprovedUntil,bool Active);

public sealed partial class HostedShopCommerce
{
    private const string ConsultationPolicy="BeforeStartFullOtherwiseByMinutes";

    internal async Task<ConsultationProvider> ReviewConsultantAsync(Guid reviewer,ConsultationProviderInput input,
        DateTimeOffset now,CancellationToken ct)
    {
        if(input.Worker==Guid.Empty || input.Worker==reviewer || (input.Active && input.ApprovedUntil<=now))
            throw new ShopRegistrationException("请填写独立核验的服务人员及准入有效期。",400);
        var reference=CleaningText(input.EvidenceReference,240);
        await using var db=await OpenAsync(ct);
        await using var tx=await db.BeginTransactionAsync(ct);
        await RequireCrewWritesAsync(db,tx,ct);
        await RequireCrewWorkerAsync(db,tx,input.Worker,await CrewOwnerAsync(db,tx,ct),ct);
        var provider=await db.QuerySingleAsync<ConsultationProvider>(new CommandDefinition("""
            INSERT INTO dbo.ConsultationProvider(Worker,ApprovalKey,EvidenceReference,ApprovedUntil,Active,ReviewedBy)
            VALUES(@Worker,@key,@reference,@expires,@Active,@reviewer)
            ON CONFLICT(Worker) DO UPDATE SET ApprovalKey=EXCLUDED.ApprovalKey,EvidenceReference=EXCLUDED.EvidenceReference,
                ApprovedUntil=EXCLUDED.ApprovedUntil,Active=EXCLUDED.Active,ReviewedBy=EXCLUDED.ReviewedBy,
                ReviewedAt=clock_timestamp()
            RETURNING Worker,ApprovalKey,ApprovedUntil,Active
            """,new{input.Worker,key=Guid.NewGuid(),reference,expires=input.ApprovedUntil.UtcDateTime,input.Active,reviewer},
            tx,cancellationToken:ct));
        await ShopAuditWriter.WriteAsync(db,tx,"ConsultationProvider",provider.ApprovalKey,"Review",reviewer,null,
            new{provider.Worker,provider.ApprovedUntil,provider.Active,reference},ct);
        await tx.CommitAsync(ct);
        return provider;
    }

    private static async Task<Guid> RequireConsultantAsync(NpgsqlConnection db,NpgsqlTransaction tx,Guid worker,DateTime endsAt,CancellationToken ct)=>
        await db.ExecuteScalarAsync<Guid?>(new CommandDefinition("""
            SELECT ApprovalKey FROM dbo.ConsultationProvider WHERE Worker=@worker AND Active AND ApprovedUntil>=@endsAt FOR SHARE
            """,new{worker,endsAt},tx,cancellationToken:ct))
        ?? throw new ShopRegistrationException("该服务人员的准入尚未核准或无法覆盖预约时段。",409);

    internal async Task<CrewSettlement> CancelConsultationAsync(Guid key,Guid buyer,DateTimeOffset now,Uri gateway,CancellationToken ct)
    {
        await using var db=await OpenAsync(ct);
        CrewSettlement result;
        await using(var tx=await db.BeginTransactionAsync(ct))
        {
            await RequireCrewWritesAsync(db,tx,ct);
            await DisputeOrderAsync(db,tx,key,buyer,ct);
            var order=await ReadCrewBookingAsync(db,tx,key,ct);
            if(order.Category!="S07" || order.CancellationPolicy!=ConsultationPolicy) throw CrewMissing();
            if(order.CancelledAt is null)
            {
                if(!order.Paid || order.State!="Booked" || order.Disputed || now.UtcDateTime>=order.StartsAt)
                    throw CrewConflict("按成交条款，已付预约开始前可申请取消；开场后的差额须核对实际咨询记录。");
                await PostCrewPaymentAsync(db,tx,order.Id,key,order.Id,null,order.WorkerCharge,0,[],buyer,ct);
                await db.ExecuteAsync(new CommandDefinition("""
                    UPDATE dbo.CrewOrder SET State='RefundPending',CancelledAt=clock_timestamp() WHERE OrderId=@Id
                    """,new{order.Id},tx,cancellationToken:ct));
                await ShopAuditWriter.WriteAsync(db,tx,"ShopOrder",key,"ConsultationCancel",buyer,null,
                    new{order.CancellationPolicy,order.WorkerCharge},ct);
            }
            result=await ReadCrewSettlementAsync(db,tx,order.Id,ct);
            await tx.CommitAsync(ct);
        }
        await ProcessCrewRefundsAsync(db,gateway,ct,key);
        return result;
    }
}
