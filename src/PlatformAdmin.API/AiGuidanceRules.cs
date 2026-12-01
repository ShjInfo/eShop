using System.Collections.ObjectModel;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using eShop.Platform.AI;

namespace eShop.PlatformAdmin.API;

internal static class AiGuidanceRules
{
    internal const string DocumentName="AiRules/opening.rules.json";
    private static readonly Lazy<Catalog> Published=new(Load);
    internal static string Version=>Published.Value.Version;
    internal static string DocumentHash=>Published.Value.Hash;
    internal static IReadOnlyDictionary<string,string> Fields=>Published.Value.Fields;

    internal static GuidanceRule[] For(string field)
    {
        var catalog=Published.Value;
        if(!catalog.Fields.ContainsKey(field))throw new ArgumentException("请选择期初向导中的指导字段。");
        return catalog.Rules.Where(r=>r.Fields.Contains(field,StringComparer.Ordinal))
            .Select(r=>new GuidanceRule(r.Id,r.Title,r.Text,r.Source)).ToArray();
    }

    private static Catalog Load()
    {
        // Only the reviewed document packaged with this backend is authoritative. A client cannot
        // select an arbitrary file, supply rules, or replace platform policy with a user message.
        using var stream=typeof(AiGuidanceRules).Assembly.GetManifestResourceStream("PlatformAdmin.API.AiRules.opening.rules.json")
            ??throw new InvalidOperationException("平台 AI 业务规则文件缺失，不能提供模型指导。");
        using var reader=new StreamReader(stream,Encoding.UTF8);
        return Parse(reader.ReadToEnd());
    }

    internal static void ValidateDocument(string json)=>Parse(json);

    private static Catalog Parse(string json)
    {
        RuleDocument? document;
        try{document=JsonSerializer.Deserialize<RuleDocument>(json,new JsonSerializerOptions {PropertyNameCaseInsensitive=true,UnmappedMemberHandling=System.Text.Json.Serialization.JsonUnmappedMemberHandling.Disallow});}
        catch(JsonException e){throw new InvalidOperationException("平台 AI 业务规则文件格式无效。",e);}
        bool Empty(string? s)=>string.IsNullOrWhiteSpace(s);
        if(document is null||document.SchemaVersion!=1||Empty(document.Version)||document.Version.Length>128
            ||document.Fields is not {Count:>0 and <=64}||document.Rules is not {Length:>0 and <=64}
            ||document.Fields.Any(f=>Empty(f.Key)||Empty(f.Value))
            ||!document.Fields.ContainsKey("review")||!document.Fields.ContainsKey("voucher-correction")
            ||document.Rules.Any(r=>r is null||Empty(r.Id)||Empty(r.Title)||Empty(r.Text)||Empty(r.Source)
                ||r.Text.Length>4000||r.Fields is not {Length:>0}||r.Fields.Distinct(StringComparer.Ordinal).Count()!=r.Fields.Length
                ||r.Fields.Any(f=>f is null||!document.Fields.ContainsKey(f)))
            ||document.Rules.Select(r=>r.Id).Distinct(StringComparer.Ordinal).Count()!=document.Rules.Length
            ||document.Fields.Keys.Any(f=>!document.Rules.Any(r=>r.Id=="SCOPE"&&r.Fields.Contains(f,StringComparer.Ordinal))))
            throw new InvalidOperationException("平台 AI 业务规则版本、条目或适用场景无效，不能提供模型指导。");
        return new(document.Version,Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(json))),
            new ReadOnlyDictionary<string,string>(document.Fields),document.Rules);
    }

    private sealed record RuleDocument(int SchemaVersion,string Version,Dictionary<string,string> Fields,RuleEntry[] Rules);
    private sealed record RuleEntry(string Id,string Title,string Text,string Source,string[] Fields);
    private sealed record Catalog(string Version,string Hash,IReadOnlyDictionary<string,string> Fields,RuleEntry[] Rules);
}