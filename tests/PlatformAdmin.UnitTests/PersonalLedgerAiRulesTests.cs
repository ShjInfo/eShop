using System.Text.Json.Nodes;
using eShop.PlatformAdmin.API;

namespace PlatformAdmin.UnitTests;

[TestClass]
public sealed class PersonalLedgerAiRulesTests
{
    private static string Json()
    {
        using var stream = typeof(PersonalLedgerAiRules).Assembly.GetManifestResourceStream("PlatformAdmin.API.AiRules.personal-ledger.rules.json")!;
        using var reader = new StreamReader(stream); return reader.ReadToEnd();
    }
    [TestMethod]
    public void PersonalRulesArePublishedScopedAndDoNotClaimUnimplementedFeatures()
    {
        PersonalLedgerAiRules.Validate(Json());
        Assert.StartsWith("personal-ledger-",PersonalLedgerAiRules.Version);
        Assert.AreEqual(64, PersonalLedgerAiRules.Hash.Length);
        foreach (string scene in new[] { "manual", "import", "duplicate", "sms", "photos", "sync", "statistics", "backup", "refund", "categories", "privacy" })
            Assert.IsTrue(PersonalLedgerAiRules.For(scene).Any(x => x.Id == "LEDGER_SCOPE"));
        Assert.IsTrue(PersonalLedgerAiRules.For("sync").Any(x => x.Text.Contains("500 MiB")));
        Assert.IsTrue(PersonalLedgerAiRules.For("backup").Any(x => x.Id == "LEDGER_BACKUP" && x.Text.Contains("删除标记")));
        Assert.IsTrue(PersonalLedgerAiRules.For("refund").Any(x => x.Id == "LEDGER_REFUND" && x.Text.Contains("不计普通收入")));
        Assert.ThrowsExactly<ArgumentException>(() => PersonalLedgerAiRules.For("../../other.rules"));
        var doc = JsonNode.Parse(Json())!; doc["rules"]![0]!["scenes"]!.AsArray().Clear();
        Assert.ThrowsExactly<InvalidOperationException>(() => PersonalLedgerAiRules.Validate(doc.ToJsonString()));
        Assert.ThrowsExactly<InvalidOperationException>(() => PersonalLedgerAiRules.Validate("{"));
    }
}
