using System.Globalization;
using System.Security.Cryptography;
using System.Text.Json;
using Dapper;
using Npgsql;

namespace eShop.PlatformAdmin.API;

public sealed record ChangeApplicationLocation(Guid Id,string Location,double Latitude,double Longitude,string Reason,string ExpectedLocation,double? ExpectedLatitude,double? ExpectedLongitude);
public sealed record ApplicationReviewIssues(Guid ApplicationId,string[] LocationIssues,Guid? SentMessageId);

public sealed partial class PlatformAdminRepository
{
    public async Task<ApplicationReviewIssues> GetApplicationReviewIssuesAsync(Guid id,CancellationToken ct)
    {
        await GetApplicationAsync(id,ct);
        await using var connection=new NpgsqlConnection(_connectionString);
        var changes=await connection.QueryAsync<LocationIssue>(new CommandDefinition("SELECT OldLocation,OldLatitude,OldLongitude,NewLocation,NewLatitude,NewLongitude,Reason FROM dbo.ShopApplicationLocationChange WHERE ApplicationId=@id ORDER BY CreatedOnUtc,Id;",new{id},cancellationToken:ct));
        var sent=await connection.ExecuteScalarAsync<Guid?>(new CommandDefinition("SELECT MessageId FROM dbo.ShopApplicationReviewNotice WHERE ApplicationId=@id;",new{id},cancellationToken:ct));
        return new(id,changes.Select(x=>$"位置调整：{Describe(x.OldLocation,x.OldLatitude,x.OldLongitude)} → {Describe(x.NewLocation,x.NewLatitude,x.NewLongitude)}\n位置修改说明：{x.Reason}").ToArray(),sent);
    }
    public async Task<ShopApplicationSummary> ChangeApplicationLocationAsync(Guid id,ChangeApplicationLocation request,string reviewerSubject,Guid reviewer,CancellationToken ct)
    {
        var location=request.Location?.Trim()??"";var reason=request.Reason?.Trim()??"";
        if(request.Id==Guid.Empty||string.IsNullOrWhiteSpace(reviewerSubject)||reviewerSubject.Length>200||reviewer==Guid.Empty)
            throw new ShopRegistrationException("修改标识或管理员身份无效。",400);
        if(location.Length>500||reason.Length is 0 or >2000)throw new ShopRegistrationException("位置最多 500 字，修改说明须填写 1 至 2000 字。",400);
        if(!double.IsFinite(request.Latitude)||Math.Abs(request.Latitude)>90||!double.IsFinite(request.Longitude)||Math.Abs(request.Longitude)>180)
            throw new ShopRegistrationException("请选择有效的 WGS84 地图坐标。",400);
        var hash=SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(request with{Location=location,Reason=reason}));
        await using var connection=new NpgsqlConnection(_connectionString);await connection.OpenAsync(ct);
        await using var transaction=(NpgsqlTransaction)await connection.BeginTransactionAsync(ct);
        await LockApplicationAsync(connection,transaction,"location-operation:"+request.Id,ct);
        await LockApplicationAsync(connection,transaction,id.ToString("D"),ct);
        var application=await connection.QuerySingleOrDefaultAsync<ShopApplicationSummary>(new CommandDefinition(ApplicationSelect+" WHERE a.Id=@id;",new{id},transaction,cancellationToken:ct))
            ??throw new ShopRegistrationException("申请不存在。",404);
        var saved=await connection.QuerySingleOrDefaultAsync<LocationChangeIdentity>(new CommandDefinition(
            "SELECT ApplicationId,ReviewerSubject,RequestHash FROM dbo.ShopApplicationLocationChange WHERE Id=@operation;",new{operation=request.Id},transaction,cancellationToken:ct));
        if(saved is not null)
        {
            if(saved.ApplicationId!=id||saved.ReviewerSubject!=reviewerSubject||!saved.RequestHash.SequenceEqual(hash))throw new ShopRegistrationException("该位置修改请求已使用，请刷新申请后重试。",409);
            await transaction.CommitAsync(ct);return application;
        }
        if(application.Status!=0)throw new ShopRegistrationException("该申请已审核，当前位置仅供查看，请刷新申请。",409);
        if(application.Location!=request.ExpectedLocation||application.Latitude!=request.ExpectedLatitude||application.Longitude!=request.ExpectedLongitude)
            throw new ShopRegistrationException("位置已被其他操作修改，请刷新申请后重新选点。",409);
        if(application.Location==location&&application.Latitude==request.Latitude&&application.Longitude==request.Longitude)
        {await transaction.CommitAsync(ct);return application;}
        await connection.ExecuteAsync(new CommandDefinition("""
            UPDATE dbo.ShopApplication SET Location=@location,Latitude=@Latitude,Longitude=@Longitude WHERE Id=@id;
            INSERT INTO dbo.ShopApplicationLocationChange(Id,ApplicationId,ReviewerSubject,ReviewerGlobalPersonId,RequestHash,OldLocation,OldLatitude,OldLongitude,NewLocation,NewLatitude,NewLongitude,Reason)
            VALUES(@operation,@id,@reviewerSubject,@reviewer,@hash,@oldLocation,@oldLatitude,@oldLongitude,@location,@Latitude,@Longitude,@reason);
            """,new{id,operation=request.Id,reviewerSubject,reviewer,hash,oldLocation=application.Location,oldLatitude=application.Latitude,oldLongitude=application.Longitude,
                location,request.Latitude,request.Longitude,reason},transaction,cancellationToken:ct));
        var result=await connection.QuerySingleAsync<ShopApplicationSummary>(new CommandDefinition(ApplicationSelect+" WHERE a.Id=@id;",new{id},transaction,cancellationToken:ct));
        await transaction.CommitAsync(ct);return result;
    }
    private static string Describe(string location,double? latitude,double? longitude)=>
        $"{(string.IsNullOrWhiteSpace(location)?"未填写地址":location)}；WGS84：{(latitude.HasValue&&longitude.HasValue?latitude.Value.ToString("F6",CultureInfo.InvariantCulture)+", "+longitude.Value.ToString("F6",CultureInfo.InvariantCulture):"未选点")}";
    private sealed record LocationChangeIdentity(Guid ApplicationId,string ReviewerSubject,byte[] RequestHash);
    private sealed record LocationIssue(string OldLocation,double? OldLatitude,double? OldLongitude,string NewLocation,double NewLatitude,double NewLongitude,string Reason);
}
