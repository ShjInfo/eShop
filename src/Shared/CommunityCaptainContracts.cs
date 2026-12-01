namespace eShop.Community;

public static class CommunityLimits
{
    public const int ShopsPerCaptain = 100;
}
public static class CommunityCaptainRole
{
    public const string Id = "community-captains";
    public const string SystemName = "CommunityCaptains";
    public const string Name = "小区团长";
}
public sealed record CommunityRoleSummary(string Id,string Name,string NormalizedName,int MemberCount);

public sealed record CommunityActor(Guid Id, string Name, bool Admin);
public sealed record CommunityAccess(bool Admin, bool Captain, bool Finance = false);
public sealed record CommunityPerson(Guid Id, string Name);
public sealed record CommunityShop(int Id, string Name, bool Disabled, string Address = "", string OwnerName = "", string Contact = "");
public sealed record CommunityOffice(string Address = "", string Hours = "", string Contact = "", double? Latitude = null, double? Longitude = null);
public sealed record CommunityCenter(double? Latitude = null,double? Longitude = null);
public sealed record CommunityWeather(bool Available,string Message,string Text="",string Temperature="",string Icon="",string FeelsLike="",string Wind="",string Humidity="",DateTimeOffset? ObservedAt=null,bool Cached=false,string[]? Attribution=null);
public sealed record CommunityCenterSuggestion(Guid DistrictId,long Version,int TotalShops,int UsedShops,CommunityCenter? Center);
public sealed record CommunityMapPromotionPolicy(int DisplayDays = 3, int IntervalDays = 15);
public sealed record CommunityMapPromotionReview(Guid DistrictId,int ShopId,string ShopName,bool Enabled,int ProductId,string Title,string Description,
    DateTimeOffset? StartsAt,DateTimeOffset? EndsAt,bool Suppressed,string? Reason,bool Configured=true);
public sealed class CommunityDistrict
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public string Name { get; set; } = "";
    public bool Active { get; set; } = true;
    public Guid? CaptainId { get; set; }
    public string CaptainName { get; set; } = "";
    public long Version { get; set; }
    public CommunityOffice Office { get; set; } = new();
    public CommunityCenter Center { get; set; } = new();
    public CommunityMapPromotionPolicy MapPromotionPolicy { get; set; } = new();
    public eShop.ShopCards.CommunityCardTheme? CardTheme { get; set; }
    public List<int> Shops { get; set; } = [];
    public List<Guid> Customers { get; set; } = [];
    public List<CommunityWork> Work { get; set; } = [];
    public List<CommunityDecision> Decisions { get; set; } = [];
    public List<CommunityNotice> Notices { get; set; } = [];
    public List<CommunityHistory> History { get; set; } = [];
}
public sealed class CommunityWork
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public string Kind { get; set; } = "事务";
    public string Title { get; set; } = "";
    public string Detail { get; set; } = "";
    public string State { get; set; } = "待受理";
    public int? ShopId { get; set; }
    public Guid? CustomerId { get; set; }
    public DateTimeOffset? DueAt { get; set; }
    public DateTimeOffset CreatedAt { get; set; } = DateTimeOffset.UtcNow;
    public List<CommunityHistory> Records { get; set; } = [];
    public List<CommunityEvidence> Files { get; set; } = [];
}
public sealed record CommunityEvidence(Guid Id, string Name, string ContentType, int Length);
public sealed record CommunityFile(CommunityEvidence Info, byte[] Data);
public sealed class CommunityDecision
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid WorkId { get; set; }
    public string Measure { get; set; } = "";
    public string Reason { get; set; } = "";
    public string EvidenceSummary { get; set; } = "";
    public List<CommunityEvidence> Evidence { get; set; } = [];
    public int? ShopId { get; set; }
    public Guid? CustomerId { get; set; }
    public string OrderReference { get; set; } = "";
    public decimal Amount { get; set; }
    public long? TargetStatusRevision { get; set; }
    public string State { get; set; } = "协商中";
    public bool JointWithAdmin { get; set; }
    public List<Guid> DistrictsAtProposal { get; set; } = [];
    public List<CommunityPerson> Participants { get; set; } = [];
    public List<Guid> ConfirmedBy { get; set; } = [];
    public Guid? AdminConfirmedBy { get; set; }
    public string? FilingNumber { get; set; }
    public DateTimeOffset? FiledAt { get; set; }
    public DateTimeOffset? ExecutedAt { get; set; }
    public string ExecutionResult { get; set; } = "";
    public List<CommunityHistory> Records { get; set; } = [];
}
public sealed class CommunityNotice
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public string Kind { get; set; } = "通知";
    public string Title { get; set; } = "";
    public string Text { get; set; } = "";
    public bool Withdrawn { get; set; }
    public DateTimeOffset CreatedAt { get; set; } = DateTimeOffset.UtcNow;
    public List<Guid> ReadBy { get; set; } = [];
    public List<Guid> Participants { get; set; } = [];
}
public sealed record CommunityHistory(Guid ActorId, string ActorName, string Action, string Text, DateTimeOffset At);
public sealed record CommunityMeeting(Guid DistrictId, string DistrictName, long Version, CommunityDecision Decision);
public sealed record CommunitySnapshot(CommunityActor Actor, CommunityDistrict[] Districts, CommunityMeeting[] Meetings,
    CommunityPerson[] People, CommunityShop[] Shops, int ActiveDistrictCount);
public sealed record CommunityServiceNotice(Guid Id, string Kind, string Title, string Text, bool Read, bool Joined);
public sealed record CommunityServiceWork(Guid Id, string Kind, string Title, string State);
public sealed record CommunityServiceDistrict(Guid Id, string Name, string CaptainName, CommunityOffice Office, CommunityServiceNotice[] Notices, CommunityServiceWork[] Work);
public sealed record CommunityServiceSnapshot(CommunityServiceDistrict[] Districts);

// Every write includes the viewed district version. The server supplies actor, scope and audit identity.
public sealed record CommunityCommand
{
    public string Action { get; init; } = "";
    public long Version { get; init; }
    public Guid? ItemId { get; init; }
    public string Name { get; init; } = "";
    public string Text { get; init; } = "";
    public string Kind { get; init; } = "";
    public string State { get; init; } = "";
    public bool Active { get; init; } = true;
    public Guid? PersonId { get; init; }
    public int? ShopId { get; init; }
    public DateTimeOffset? DueAt { get; init; }
    public string OrderReference { get; init; } = "";
    public decimal Amount { get; init; }
    public string FileName { get; init; } = "";
    public string ContentType { get; init; } = "";
    public byte[] Data { get; init; } = [];
    public CommunityOffice? Office { get; init; }
    public CommunityCenter? Center { get; init; }
    public CommunityMapPromotionPolicy? MapPromotionPolicy { get; init; }
    public eShop.ShopCards.CommunityCardTheme? CardTheme { get; init; }
}
