using eShop.Platform.AI;
using eShop.PlatformAdmin.API;
using Microsoft.Extensions.Configuration;

namespace PlatformAdmin.UnitTests;

[TestClass]
public sealed class PersonalLedgerAiGuidanceTests
{
    private sealed class NeverCall : IHttpClientFactory
    { public HttpClient CreateClient(string name) => throw new AssertFailedException("Disabled guidance must not call any model provider."); }

    [TestMethod]
    public async Task DisabledModelReturnsPublishedRulesWithoutInventingUsageOrCallingProvider()
    {
        var config = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?> { ["AiGuidance:Enabled"] = "false" }).Build();
        var service = new PersonalLedgerAiGuidance(new AiGuidanceModel(new NeverCall(), config), config);
        var result = await service.AskAsync(Guid.NewGuid(), new PersonalLedgerAiQuestion(Guid.NewGuid(), "manual", "手工记账怎样保存？"), CancellationToken.None);
        Assert.AreEqual("RulesOnly", result.Source); Assert.IsNull(result.Usage); Assert.AreEqual(0m, result.EstimatedCost);
        Assert.AreEqual(PersonalLedgerAiRules.Version, result.RulesVersion);
        Assert.IsTrue(result.Rules.Any(x => x.Id == "LEDGER_SCOPE"));
        Assert.IsTrue(result.Rules.Any(x => x.Id == "LEDGER_MANUAL"));
    }

    [TestMethod]
    public async Task InvalidActorRequestAndUnpublishedSceneAreRejectedBeforeModel()
    {
        var config = new ConfigurationBuilder().Build();
        var service = new PersonalLedgerAiGuidance(new AiGuidanceModel(new NeverCall(), config), config);
        var question = new PersonalLedgerAiQuestion(Guid.NewGuid(), "manual", "如何记账？");
        await Assert.ThrowsExactlyAsync<AiGuidanceException>(() => service.AskAsync(Guid.Empty, question, CancellationToken.None));
        await Assert.ThrowsExactlyAsync<AiGuidanceException>(() => service.AskAsync(Guid.NewGuid(), question with { RequestId = Guid.Empty }, CancellationToken.None));
        await Assert.ThrowsExactlyAsync<AiGuidanceException>(() => service.AskAsync(Guid.NewGuid(), question with { Scene = "arbitrary-file" }, CancellationToken.None));
    }
}
