namespace eShop.Weather;

public sealed record WeatherConfigurationInput(long ExpectedRevision,bool Enabled,string ApiHost,string DeveloperId,string ProjectId,string CredentialId,string? PrivateKeyPem=null);
public sealed record WeatherTestInput(WeatherConfigurationInput Configuration,Guid CommunityId);
public sealed record WeatherTestCommunity(Guid Id,string Name);
public sealed record WeatherConfigurationView(long Revision,bool Enabled,string ApiHost,string DeveloperId,string ProjectId,string CredentialId,
    bool HasPrivateKey,bool KeyReadable,string KeyFingerprint,string Source,DateTimeOffset? UpdatedAt,WeatherTestCommunity[] Communities);
public sealed record WeatherConnectionResult(bool Success,string Message,string CommunityName,DateTimeOffset TestedAt,eShop.Community.CommunityWeather? Weather=null);
