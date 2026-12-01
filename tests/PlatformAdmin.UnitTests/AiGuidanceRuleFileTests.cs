using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;
using eShop.PlatformAdmin.API;

namespace PlatformAdmin.UnitTests;

[TestClass]
public sealed class AiGuidanceRuleFileTests
{
    private static string PublishedJson()
    {
        using var stream=typeof(PlatformAdminRepository).Assembly.GetManifestResourceStream("PlatformAdmin.API.AiRules.opening.rules.json")!;
        using var reader=new StreamReader(stream,Encoding.UTF8);
        return reader.ReadToEnd();
    }

    [TestMethod]
    public void PublishedFileIsPackagedAndItsVersionAndFingerprintMatchRuntime()
    {
        var json=PublishedJson();var document=JsonNode.Parse(json)!;
        Assert.AreEqual(document["version"]!.GetValue<string>(),AiGuidanceRules.Version);
        Assert.AreEqual(Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(json))),AiGuidanceRules.DocumentHash);
        AiGuidanceRules.ValidateDocument(json);
        foreach(var field in AiGuidanceRules.Fields.Keys)
        {
            var rules=AiGuidanceRules.For(field);
            Assert.IsTrue(rules.Any(r=>r.Id=="SCOPE"));
            Assert.AreEqual(rules.Length,rules.Select(r=>r.Id).Distinct().Count());
        }
    }

    [TestMethod]
    public void BusinessScenesSelectRelevantRulesWithoutLeakingCorrectionDraftInstructions()
    {
        CollectionAssert.AreEquivalent(new[]{"SCOPE","DATE","DRAFT","FUNDS","BRIDGE","CORRECTION"},AiGuidanceRules.For("funds").Select(r=>r.Id).ToArray());
        CollectionAssert.AreEquivalent(new[]{"SCOPE","DATE","FUNDS","BRIDGE","CORRECTION","CORRECTION_DRAFT","CORRECTION_EVIDENCE","CORRECTION_PERIOD"},
            AiGuidanceRules.For("voucher-correction").Select(r=>r.Id).ToArray());
        Assert.ThrowsExactly<ArgumentException>(()=>AiGuidanceRules.For("../../external-rules"));
    }

    [TestMethod]
    public void InvalidOrIncompleteDocumentsFailClosed()
    {
        void Reject(Action<JsonNode> change)
        {
            var document=JsonNode.Parse(PublishedJson())!;change(document);
            Assert.ThrowsExactly<InvalidOperationException>(()=>AiGuidanceRules.ValidateDocument(document.ToJsonString()));
        }
        Reject(d=>d["schemaVersion"]=99);
        Reject(d=>d["version"]="");
        Reject(d=>d["rules"]!.AsArray().Add(d["rules"]![0]!.DeepClone()));
        Reject(d=>d["rules"]![0]!["fields"]!.AsArray().Add("unregistered-scene"));
        Reject(d=>d["rules"]![0]!["fields"]!.AsArray().RemoveAt(0));
        Reject(d=>d["rules"]![0]!["text"]="");
        Assert.ThrowsExactly<InvalidOperationException>(()=>AiGuidanceRules.ValidateDocument("{"));
    }
}
