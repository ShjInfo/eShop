#nullable enable
using System.Net;
using System.Text;
using System.Text.Json;
using eShop.Platform.AI;
using eShop.PlatformAdmin.API;
using Microsoft.Extensions.Configuration;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace PlatformAdmin.UnitTests;

[TestClass]
public sealed class LedgerRecognitionTests
{
    [TestMethod]
    public async Task RulesRequireConsentReviewAndSupportWithdrawalAcrossReload()
    {
        string directory = Path.Combine(AppContext.BaseDirectory, "ledger-rule-test-" + Guid.NewGuid().ToString("N"));
        string path = Path.Combine(directory, "rules.json");
        try
        {
            var store = new LedgerRecognitionRuleStore(path); var actor = Guid.NewGuid();
            string[] headers = ["交易日期", "金额"];
            var rule = new LedgerRecognitionRule("columns", new() { ["date"] = 0, ["amount"] = 1 });
            var input = new LedgerRuleContribution(Guid.NewGuid(), Guid.NewGuid(), "银行", headers, rule, true);
            await Assert.ThrowsExactlyAsync<AiGuidanceException>(() => store.ContributeAsync(actor, input with { Consent = false }, default));
            await store.ContributeAsync(actor, input, default); await store.ContributeAsync(actor, input with { ContributionId = Guid.NewGuid() }, default);
            var candidates = await store.ListAsync(default); Assert.HasCount(1, candidates); Assert.AreEqual(1, candidates[0].Confirmations);
            Assert.IsNull((await store.FindAsync("银行", headers, default)).Rule);
            await store.ReviewAsync(actor, candidates[0].Id, new("Publish", "已核对公共银行字段"), default);
            var reloaded = new LedgerRecognitionRuleStore(path); Assert.IsNotNull((await reloaded.FindAsync("银行", headers, default)).Rule);
            await reloaded.ReviewAsync(actor, candidates[0].Id, new("Withdraw", "发现兼容性问题"), default);
            Assert.IsNull((await reloaded.FindAsync("银行", headers, default)).Rule);
            string file = await File.ReadAllTextAsync(path); Assert.DoesNotContain("Text\"", file); Assert.DoesNotContain("Amount\":12", file);
        }
        finally { if (Directory.Exists(directory)) Directory.Delete(directory, true); }
    }
    [TestMethod]
    public async Task PrivateLabelsCannotEnterRuleFile()
    {
        var store = new LedgerRecognitionRuleStore(Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N"), "rules.json"));
        await Assert.ThrowsExactlyAsync<AiGuidanceException>(() => store.ContributeAsync(Guid.NewGuid(), new(Guid.NewGuid(), Guid.NewGuid(), "银行", ["张某的日期", "金额"], new("columns", new() { ["date"] = 0, ["amount"] = 1 }), true), default));
    }
    [TestMethod]
    public void ReceiptCannotBeReplayedAcrossActorsOrChangedContent()
    {
        var receipts = new LedgerRecognitionReceipts(); var actor = Guid.NewGuid();
        var rule = new LedgerRecognitionRule("sms", [], "消费人民币", "元");
        var input = new LedgerRecognitionRequest(Guid.NewGuid(), "sms", "银行短信", [], "消费人民币12元", true);
        var answer = new LedgerRecognitionAnswer(input.RequestId, "Model", rule, "v1", "key", null, 0, "candidate");
        receipts.Put(actor, input, "hash", answer);
        Assert.IsNull(receipts.Get(Guid.NewGuid(), input.RequestId, "hash"));
        Assert.ThrowsExactly<AiGuidanceException>(() => receipts.Get(actor, input.RequestId, "changed"));
        Assert.ThrowsExactly<AiGuidanceException>(() => receipts.Authorize(Guid.NewGuid(), new(input.RequestId, Guid.NewGuid(), "银行短信", [], rule, true)));
        Assert.IsTrue(LedgerRecognitionService.SmsMatches(rule, input.Text));
        Assert.IsFalse(LedgerRecognitionService.SmsMatches(rule, input.Text + "消费人民币20元"));
    }
    [TestMethod]
    public async Task ModelUsesExplicitConsentMinimalHeadersAndOneMeteredCall()
    {
        var config = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?> { ["AiGuidance:Enabled"] = "true", ["AiGuidance:Qwen:ApiKey"] = "synthetic-test-key" }).Build();
        var transport = new ModelTransport(); var meter = new Meter();
        var store = new LedgerRecognitionRuleStore(Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N"), "rules.json"));
        var service = new LedgerRecognitionService(new AiGuidanceModel(transport, config), store, new(), meter);
        var input = new LedgerRecognitionRequest(Guid.NewGuid(), "columns", "银行", ["交易日期", "金额"], "", false);
        var actor = Guid.NewGuid();
        await Assert.ThrowsExactlyAsync<AiGuidanceException>(() => service.RecognizeAsync(actor, input, default)); Assert.AreEqual(0, transport.Calls);
        await Assert.ThrowsExactlyAsync<AiGuidanceException>(() => service.RecognizeAsync(actor, input with { Consent = true, Text = "CUSTOMER-ROW 123.45" }, default));
        input = input with { Consent = true };
        var answer = await service.RecognizeAsync(actor, input, default);
        Assert.IsNotNull(answer.Rule); Assert.AreEqual("Completed", meter.State); Assert.AreEqual(1, meter.Reservations);
        var replay = await service.RecognizeAsync(actor, input, default); Assert.AreEqual(answer, replay); Assert.AreEqual(1, transport.Calls);
        Assert.DoesNotContain("CUSTOMER-ROW", transport.Body); Assert.DoesNotContain("123.45", transport.Body);
        using var request = JsonDocument.Parse(transport.Body);
        using var context = JsonDocument.Parse(request.RootElement.GetProperty("messages")[1].GetProperty("content").GetString()!);
        Assert.AreEqual("", context.RootElement.GetProperty("text").GetString());
        Assert.AreEqual(2, context.RootElement.GetProperty("headers").GetArrayLength());
    }
    private sealed class ModelTransport : HttpMessageHandler, IHttpClientFactory
    {
        internal int Calls; internal string Body = "";
        internal bool Oversized;
        public HttpClient CreateClient(string name) => new(this, false);
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            Calls++; Body = await request.Content!.ReadAsStringAsync(ct);
            if (Oversized) return new(HttpStatusCode.OK) { Content = new StringContent(new string('x', 128 * 1024 + 1)) };
            string rule = JsonSerializer.Serialize(new { kind = "columns", columns = new { date = 0, amount = 1 }, amountPrefix = "", amountSuffix = "", direction = "支出", currency = "CNY" });
            return new(HttpStatusCode.OK) { Content = new StringContent(JsonSerializer.Serialize(new { model = "qwen-flash", choices = new[] { new { message = new { content = rule } } }, usage = new { prompt_tokens = 100, completion_tokens = 30 } }), Encoding.UTF8, "application/json") };
        }
    }
    [TestMethod]
    public async Task OversizedModelResponseIsBoundedAndMarkedForReconciliation()
    {
        var config = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?> { ["AiGuidance:Enabled"] = "true", ["AiGuidance:Qwen:ApiKey"] = "synthetic-test-key" }).Build();
        var transport = new ModelTransport { Oversized = true }; var meter = new Meter();
        var store = new LedgerRecognitionRuleStore(Path.Combine(AppContext.BaseDirectory, "unused-rule-" + Guid.NewGuid().ToString("N"), "rules.json"));
        var service = new LedgerRecognitionService(new AiGuidanceModel(transport, config), store, new(), meter);
        await Assert.ThrowsExactlyAsync<AiGuidanceException>(() => service.RecognizeAsync(Guid.NewGuid(), new(Guid.NewGuid(), "columns", "银行", ["交易日期", "金额"], "", true), default));
        Assert.AreEqual("NeedsReconciliation", meter.State); Assert.AreEqual(1, transport.Calls);
    }
    private sealed class Meter : ILedgerRecognitionUsage
    {
        internal int Reservations; internal string State = "";
        public Task ReserveAsync(Guid actor, Guid id, string requestHash, string version, string rulesHash, GuidanceModelConfig model, decimal reserve, CancellationToken ct) { Reservations++; return Task.CompletedTask; }
        public Task CompleteAsync(Guid actor, Guid id, AiTokenUsage? usage, decimal? cost, string state, CancellationToken ct) { State = state; return Task.CompletedTask; }
    }
}
