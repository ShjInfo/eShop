using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using eShop.Platform.AI;

namespace eShop.PlatformAdmin.API;

// Singleton, bounded one-hour receipt/result cache. Contains templates and keyed hashes, never raw SMS or bill rows.
internal sealed class LedgerRecognitionReceipts : IDisposable
{
    private sealed record Receipt(Guid Actor, Guid Id, string Hash, string TemplateKey, string Source, string[] Headers, LedgerRecognitionAnswer Answer, DateTimeOffset Expires);
    private readonly Dictionary<(Guid, Guid), Receipt> _items = [];
    private readonly object _gate = new();
    private readonly byte[] _key = RandomNumberGenerator.GetBytes(32);
    private readonly Timer _timer;
    public LedgerRecognitionReceipts() => _timer = new(_ => { lock (_gate) Prune(); }, null, TimeSpan.FromMinutes(1), TimeSpan.FromMinutes(1));
    public void Dispose() => _timer.Dispose();
    internal string Hash(string text) => Convert.ToHexString(HMACSHA256.HashData(_key, Encoding.UTF8.GetBytes(text)));
    internal LedgerRecognitionAnswer? Get(Guid actor, Guid id, string hash)
    {
        lock (_gate)
        {
            Prune();
            if (!_items.TryGetValue((actor, id), out var receipt)) return null;
            if (receipt.Hash != hash) throw new AiGuidanceException(409, "相同请求编号不能提交不同识别内容。");
            return receipt.Answer;
        }
    }
    internal void Put(Guid actor, LedgerRecognitionRequest input, string hash, LedgerRecognitionAnswer answer)
    {
        lock (_gate)
        {
            Prune();
            // Conservative bounded cache: <=256 results, <=8 KiB JSON each, plus managed string/object overhead.
            if (_items.Count >= 256 || _items.Values.Count(x => x.Actor == actor) >= 16) throw new AiGuidanceException(429, "识别结果缓存已满，请稍后重试。");
            if (JsonSerializer.SerializeToUtf8Bytes(new { input.Headers, answer }).Length > 8 * 1024) throw new AiGuidanceException(400, "识别模板过大。");
            // 59 minutes + <=1 minute sweep keeps idle receipts below one hour.
            _items[(actor, input.RequestId)] = new(actor, input.RequestId, hash, answer.TemplateKey, input.Source, input.Headers.ToArray(), answer, DateTimeOffset.UtcNow.AddMinutes(59));
        }
    }
    internal void Authorize(Guid actor, LedgerRuleContribution input)
    {
        if (input.Rule is null || input.Headers is null || !input.Consent) throw new AiGuidanceException(400, "需要本人单独授权的规则贡献。");
        lock (_gate)
        {
            Prune();
            if (!_items.TryGetValue((actor, input.RequestId), out var row) || row.Answer.Rule is null || row.Source != input.Source ||
                !row.Headers.SequenceEqual(input.Headers) || row.Answer.Rule.Kind != input.Rule.Kind)
                throw new AiGuidanceException(409, "识别确认凭证已过期或不属于本人本次内容；本机账本保存不受影响。");
        }
    }
    private void Prune() { foreach (var row in _items.Where(x => x.Value.Expires <= DateTimeOffset.UtcNow).ToArray()) _items.Remove(row.Key); }
}

internal sealed class LedgerRecognitionService(AiGuidanceModel model, LedgerRecognitionRuleStore store, LedgerRecognitionReceipts receipts, ILedgerRecognitionUsage usage)
{
    private sealed record PromptFile(int SchemaVersion, string Version, string Instruction);
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web) { UnmappedMemberHandling = System.Text.Json.Serialization.JsonUnmappedMemberHandling.Disallow };
    private static readonly Lazy<(PromptFile Doc, string Hash)> Prompt = new(() =>
    {
        using var stream = typeof(LedgerRecognitionService).Assembly.GetManifestResourceStream("PlatformAdmin.API.AiRules.ledger-recognition.rules.json") ?? throw new InvalidOperationException("识别规则文件缺失。");
        using var reader = new StreamReader(stream); string text = reader.ReadToEnd();
        var doc = JsonSerializer.Deserialize<PromptFile>(text, Json);
        if (doc is null || doc.SchemaVersion != 1 || string.IsNullOrWhiteSpace(doc.Version) || string.IsNullOrWhiteSpace(doc.Instruction)) throw new InvalidOperationException("识别规则文件无效。");
        return (doc, Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(text))));
    });
    internal LedgerRecognitionPrivacyInfo Privacy()
    {
        var settings = model.ReadConfig();
        return new(settings is not null, settings?.Provider ?? "未配置", settings?.Model ?? "未配置",
            "AI默认关闭。文件仅发送选中的列标题；短信仅发送你核对并确认的脱敏文本。平台不保存原始文件和短信作规则材料。第三方模型将处理本次发送内容，其保存期限按服务商及平台合同执行；无法接受时请关闭AI使用本机识别。贡献规则另行自愿授权。识别结果须人工确认。请求编号、规则版本和用量元数据用于审计。");
    }
    internal async Task<LedgerRecognitionAnswer> RecognizeAsync(Guid actor, LedgerRecognitionRequest input, CancellationToken ct)
    {
        if (!input.Consent || actor == Guid.Empty || input.RequestId == Guid.Empty || input.Kind is not ("columns" or "sms") ||
            input.Source is not ("微信" or "支付宝" or "银行" or "银行短信") || input.Headers is null || input.Headers.Length > 50 || input.Headers.Any(x => string.IsNullOrWhiteSpace(x) || x.Length > 60) || input.Text is null || input.Text.Length > 4000 ||
            input.Kind == "columns" && (input.Headers.Length == 0 || input.Text.Length != 0 || input.Source == "银行短信") ||
            input.Kind == "sms" && (input.Headers.Length != 0 || input.Source != "银行短信" || string.IsNullOrWhiteSpace(input.Text)))
            throw new AiGuidanceException(400, "请确认本次发送授权、列标题或脱敏短信；不接受账单明细行。");
        if (input.Kind == "sms" && LedgerRecognitionValidation.Redact(input.Text) != input.Text) throw new AiGuidanceException(400, "请先在客户端脱敏并核对短信内容。");
        var prompt = Prompt.Value; // Fail closed before invoking any model.
        string hash = receipts.Hash(JsonSerializer.Serialize(input, Json));
        var replay = receipts.Get(actor, input.RequestId, hash); if (replay is not null) return replay;
        string template = LedgerRecognitionValidation.TemplateKey(input.Kind, input.Source, input.Headers);
        var (published, version) = await store.FindAsync(input.Source, input.Headers, ct);
        if (input.Kind == "sms")
        {
            var sms = await store.SmsAsync(ct); version = sms.Version;
            var matching = sms.Rules.Where(x => SmsMatches(x, input.Text)).ToArray();
            published = matching.Length == 1 ? matching[0] : null;
        }
        if (published is not null)
        {
            var answer = new LedgerRecognitionAnswer(input.RequestId, "PublishedRule", published, version, template, null, 0, "使用已审核发布的识别规则，本次未调用模型；仍须核对原始交易。");
            receipts.Put(actor, input, hash, answer); return answer;
        }
        var settings = model.ReadConfig();
        if (settings is null) return new(input.RequestId, "Unavailable", null, version, template, null, 0, "平台模型未启用，请继续本机解析或手工映射。");
        string context = JsonSerializer.Serialize(new { input.Kind, input.Source, input.Headers, input.Text, rulesVersion = version, promptVersion = prompt.Doc.Version }, Json);
        int bytes = Encoding.UTF8.GetByteCount(prompt.Doc.Instruction) + Encoding.UTF8.GetByteCount(context) + 500;
        if (bytes > 24000) throw new AiGuidanceException(400, "识别上下文过长。");
        await usage.ReserveAsync(actor, input.RequestId, hash, version + "/" + prompt.Doc.Version, prompt.Hash, settings,
            AiGuidanceModel.Cost(new(bytes, 0, settings.MaxOutput), settings.Price), ct);
        using var life = new CancellationTokenSource(TimeSpan.FromSeconds(70));
        try
        {
            var reply = await model.CallAsync(settings, prompt.Doc.Instruction, context, life.Token);
            var cost = AiGuidanceModel.Cost(reply.Usage, settings.Price);
            LedgerRecognitionRule? rule = null;
            try
            {
                rule = JsonSerializer.Deserialize<LedgerRecognitionRule>(reply.Text, Json);
                LedgerRecognitionValidation.Validate(rule!, input.Kind, input.Headers.Length);
                if (input.Kind == "columns") LedgerRecognitionValidation.ValidateHeaders(rule!, input.Headers);
                else if (!SmsMatches(rule!, input.Text)) rule = null;
            }
            catch (Exception ex) when (ex is JsonException or FormatException) { rule = null; }
            await usage.CompleteAsync(actor, input.RequestId, reply.Usage, cost, rule is null ? "InvalidResponse" : "Completed", life.Token);
            var answer = new LedgerRecognitionAnswer(input.RequestId, "Model", rule, version + "/" + prompt.Doc.Version, template, reply.Usage, cost,
                rule is null ? "AI未能给出有效且唯一的模板，请手工核对；已记录实际用量。" : "AI仅提供候选字段模板，未直接记账；请核对并确认。费用为平台预估，未向客户扣费。");
            receipts.Put(actor, input, hash, answer); return answer;
        }
        catch (Exception ex) when (ex is HttpRequestException or InvalidDataException or JsonException or OperationCanceledException or InvalidOperationException or KeyNotFoundException)
        {
            using var finish = new CancellationTokenSource(TimeSpan.FromSeconds(10));
            await usage.CompleteAsync(actor, input.RequestId, null, null, "NeedsReconciliation", finish.Token);
            throw new AiGuidanceException(503, "模型调用或用量未确认，已标记待对账，不会自动重复调用；可继续本机记账。");
        }
    }
    internal async Task<LedgerRuleFeedbackResult> ContributeAsync(Guid actor, LedgerRuleContribution input, CancellationToken ct)
    { receipts.Authorize(actor, input); return await store.ContributeAsync(actor, input, ct); }
    internal static bool SmsMatches(LedgerRecognitionRule rule, string text)
    {
        LedgerRecognitionValidation.Validate(rule, "sms", 0);
        var matches = Regex.Matches(text, Regex.Escape(rule.AmountPrefix) + @"\s*(?<amount>\d+(?:,\d{3})*(?:\.\d{1,2})?)(?![\d.,])\s*" + Regex.Escape(rule.AmountSuffix), RegexOptions.CultureInvariant, TimeSpan.FromMilliseconds(100));
        return matches.Count == 1;
    }
}
