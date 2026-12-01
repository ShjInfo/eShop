#nullable enable
namespace eShop.Chat;
public sealed record ContactDiscoverySettings(bool DiscoverContacts,bool AllowPhoneDiscovery,bool PhoneVerified,bool RuntimeReady,int ConsentVersion=1);
public sealed record ContactDiscoverySettingsInput(bool DiscoverContacts,bool AllowPhoneDiscovery,int ConsentVersion=1);
public sealed record ContactDiscoveryStartInput(int Count);
public sealed record ContactDiscoveryStart(Guid Session,string Setup,DateTime ExpiresOnUtc,string Protocol="OpenMined-PSI-2.0.6-ECDH-RAW");
public sealed record ContactDiscoveryEvaluate(Guid Session,string Request);
public sealed record ContactDiscoveryEvaluation(string Response);
public sealed record ContactDiscoveryResolve(Guid Session,string[] Lookups);
public sealed record ContactDiscoveryCandidate(string Lookup,string Name,string Ticket,string? AvatarUrl=null);
public sealed record ContactDiscoveryTicket(string Ticket);
public sealed record ContactDiscoveryRecipient(string Subject,Guid Person,string Name);
