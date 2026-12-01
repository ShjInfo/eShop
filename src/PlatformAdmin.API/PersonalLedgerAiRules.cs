using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using eShop.Platform.AI;

namespace eShop.PlatformAdmin.API;

internal static class PersonalLedgerAiRules
{
    private sealed record Entry(string Id, string Title, string Text, string Source, string[] Scenes);
    private sealed record Document(int SchemaVersion, string Version, string[] Scenes, Entry[] Rules);
    private static readonly Lazy<(Document Document, string Hash)> Published = new(() =>
    {
        using var stream = typeof(PersonalLedgerAiRules).Assembly.GetManifestResourceStream("PlatformAdmin.API.AiRules.personal-ledger.rules.json")
            ?? throw new InvalidOperationException("小账本 AI 规则缺失。");
        using var reader = new StreamReader(stream, Encoding.UTF8); return Parse(reader.ReadToEnd());
    });
    internal static string Version => Published.Value.Document.Version;
    internal static string Hash => Published.Value.Hash;
    internal static GuidanceRule[] For(string scene)
    {
        var doc = Published.Value.Document;
        if (!doc.Scenes.Contains(scene, StringComparer.Ordinal)) throw new ArgumentException("不支持此记账指导场景。");
        return doc.Rules.Where(x => x.Scenes.Contains(scene, StringComparer.Ordinal)).Select(x => new GuidanceRule(x.Id, x.Title, x.Text, x.Source)).ToArray();
    }
    internal static void Validate(string json) => _ = Parse(json);
    private static (Document, string) Parse(string json)
    {
        Document? doc;
        try { doc = JsonSerializer.Deserialize<Document>(json, new JsonSerializerOptions { PropertyNameCaseInsensitive = true, UnmappedMemberHandling = System.Text.Json.Serialization.JsonUnmappedMemberHandling.Disallow }); }
        catch (JsonException ex) { throw new InvalidOperationException("小账本 AI 规则格式无效。", ex); }
        if (doc is null || doc.SchemaVersion != 1 || string.IsNullOrWhiteSpace(doc.Version) || doc.Version.Length > 128 ||
            doc.Scenes is not { Length: > 0 and <= 16 } || doc.Scenes.Distinct().Count() != doc.Scenes.Length || doc.Rules is not { Length: > 0 and <= 32 } ||
            doc.Rules.Any(x => x is null || string.IsNullOrWhiteSpace(x.Id) || string.IsNullOrWhiteSpace(x.Title) || string.IsNullOrWhiteSpace(x.Text) || x.Text.Length > 4000 ||
                string.IsNullOrWhiteSpace(x.Source) || x.Scenes is not { Length: > 0 } || x.Scenes.Any(s => !doc.Scenes.Contains(s))) ||
            doc.Rules.Select(x => x.Id).Distinct().Count() != doc.Rules.Length ||
            doc.Scenes.Any(s => !doc.Rules.Any(x => x.Id == "LEDGER_SCOPE" && x.Scenes.Contains(s))))
            throw new InvalidOperationException("小账本 AI 规则版本、场景或权限边界不完整。");
        return (doc, Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(json))));
    }
}
