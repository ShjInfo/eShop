using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using eShop.Platform.AI;

namespace eShop.PlatformAdmin.API;

// Only public header names / literal transaction anchors reach this file. Never store ledger rows or SMS.
internal sealed class LedgerRecognitionRuleStore
{
    private readonly string _file;
    private readonly SemaphoreSlim _gate = new(1, 1);
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);
    internal sealed record Audit(string RuleId, string Decision, string Reason, Guid Reviewer, DateTimeOffset At);
    internal sealed record Document(int SchemaVersion, long Revision, LedgerRuleCandidate[] Rules, string[] Receipts, Audit[] Reviews);
    public LedgerRecognitionRuleStore(IConfiguration config) : this(Path.Combine(config["LedgerRecognition:RuleDirectory"] ?? Path.Combine(AppContext.BaseDirectory, "data", "ledger-recognition-rules"), "rules.json")) { }
    internal LedgerRecognitionRuleStore(string file) => _file = Path.GetFullPath(file);
    private async Task<Document> ReadAsync(CancellationToken ct)
    {
        if (!File.Exists(_file)) return new(1, 0, [], [], []);
        if (new FileInfo(_file).Length > 2 * 1024 * 1024) throw new InvalidOperationException("账单识别规则文件超限。");
        var doc = JsonSerializer.Deserialize<Document>(await File.ReadAllTextAsync(_file, ct), Json);
        if (doc is null || doc.SchemaVersion != 1 || doc.Rules is null || doc.Rules.Length > 500 || doc.Receipts is null || doc.Receipts.Length > 2000 || doc.Reviews is null || doc.Reviews.Length > 1000 ||
            doc.Rules.Any(x => x is null || !LedgerRecognitionValidation.CanContribute(x.Rule, x.Headers) || x.Status is not ("Pending" or "Published" or "Rejected" or "Withdrawn")))
            throw new InvalidOperationException("账单识别规则文件无效，已停止使用。");
        foreach (var row in doc.Rules.Where(x => x.Rule.Kind == "columns")) LedgerRecognitionValidation.ValidateHeaders(row.Rule, row.Headers);
        return doc;
    }
    private async Task SaveAsync(Document doc, CancellationToken ct)
    {
        byte[] bytes = JsonSerializer.SerializeToUtf8Bytes(doc, Json);
        if (bytes.Length > 2 * 1024 * 1024) throw new AiGuidanceException(507, "规则库已达空间限制，请管理员归档后继续。");
        Directory.CreateDirectory(Path.GetDirectoryName(_file)!);
        string temp = _file + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try { await File.WriteAllBytesAsync(temp, bytes, ct); File.Move(temp, _file, true); }
        finally { if (File.Exists(temp)) File.Delete(temp); }
    }
    internal async Task<LedgerRuleCandidate[]> ListAsync(CancellationToken ct)
    { await _gate.WaitAsync(ct); try { return (await ReadAsync(ct)).Rules.OrderByDescending(x => x.UpdatedAt).ToArray(); } finally { _gate.Release(); } }
    internal async Task<(LedgerRecognitionRule? Rule, string Version)> FindAsync(string source, string[] headers, CancellationToken ct)
    {
        await _gate.WaitAsync(ct);
        try
        {
            var doc = await ReadAsync(ct);
            // SMS anchors are additionally checked against the local message; several distinct templates may coexist.
            var rules = doc.Rules.Where(x => x.Status == "Published" && x.Source == source && x.Rule.Kind == "columns" && x.Headers.SequenceEqual(headers)).ToArray();
            return (rules.Length == 1 ? rules[0].Rule : null, "ledger-recognition-1." + doc.Revision);
        }
        finally { _gate.Release(); }
    }
    internal async Task<(LedgerRecognitionRule[] Rules, string Version)> SmsAsync(CancellationToken ct)
    {
        await _gate.WaitAsync(ct);
        try { var doc = await ReadAsync(ct); return (doc.Rules.Where(x => x.Status == "Published" && x.Source == "银行短信" && x.Rule.Kind == "sms").Select(x => x.Rule).ToArray(), "ledger-recognition-1." + doc.Revision); }
        finally { _gate.Release(); }
    }
    internal async Task<LedgerRuleFeedbackResult> ContributeAsync(Guid actor, LedgerRuleContribution input, CancellationToken ct)
    {
        if (!input.Consent || actor == Guid.Empty || input.ContributionId == Guid.Empty || input.RequestId == Guid.Empty || input.Source is not ("微信" or "支付宝" or "银行" or "银行短信") ||
            !LedgerRecognitionValidation.CanContribute(input.Rule, input.Headers))
            throw new AiGuidanceException(400, "未授权，或模板含有非公共字段；未收集规则材料。");
        if (input.Rule.Kind == "columns") LedgerRecognitionValidation.ValidateHeaders(input.Rule, input.Headers);
        var canonical = input.Rule with { Columns = input.Rule.Columns.OrderBy(x => x.Key, StringComparer.Ordinal).ToDictionary(x => x.Key, x => x.Value) };
        string id = LedgerRecognitionValidation.TemplateKey(canonical.Kind, input.Source, input.Headers) + "-" + Hash(JsonSerializer.Serialize(canonical, Json))[..16];
        string receipt = Hash(actor.ToString("N") + "|" + id); // At most one confirmation per person/template.
        await _gate.WaitAsync(ct);
        try
        {
            var doc = await ReadAsync(ct);
            if (doc.Receipts.Contains(receipt)) return new(true, "本人的此项规则确认已收集，不重复累计。");
            if (doc.Receipts.Length >= 2000) throw new AiGuidanceException(507, "规则确认记录已达限制，账本保存不受影响。");
            var old = doc.Rules.FirstOrDefault(x => x.Id == id);
            if (old is null && doc.Rules.Length >= 500) throw new AiGuidanceException(507, "识别规则候选已达500条限制，账本保存不受影响。");
            var candidate = old is null ? new LedgerRuleCandidate(id, "Pending", input.Source, input.Headers.ToArray(), canonical, 1, "", DateTimeOffset.UtcNow)
                : old with { Confirmations = Math.Min(2000, old.Confirmations + 1), UpdatedAt = DateTimeOffset.UtcNow };
            await SaveAsync(doc with { Rules = doc.Rules.Where(x => x.Id != id).Append(candidate).ToArray(), Receipts = [.. doc.Receipts, receipt] }, ct);
            return new(true, "仅公共字段映射或短信定位模板已进入规则候选；审核发布后才复用。");
        }
        finally { _gate.Release(); }
    }
    internal async Task<LedgerRuleCandidate> ReviewAsync(Guid actor, string id, LedgerRuleReview input, CancellationToken ct)
    {
        if (input.Decision is not ("Publish" or "Reject" or "Withdraw") || string.IsNullOrWhiteSpace(input.Reason) || input.Reason.Length > 200)
            throw new AiGuidanceException(400, "请选择发布、驳回或停用，并填写不含个人资料的审核说明（200字内）。");
        await _gate.WaitAsync(ct);
        try
        {
            var doc = await ReadAsync(ct);
            var old = doc.Rules.FirstOrDefault(x => x.Id == id) ?? throw new AiGuidanceException(404, "规则不存在。");
            if (doc.Reviews.Length >= 1000) throw new AiGuidanceException(507, "审核记录已达限制，请归档后继续。");
            long revision = checked(doc.Revision + 1);
            var next = old with { Status = input.Decision switch { "Publish" => "Published", "Reject" => "Rejected", _ => "Withdrawn" }, Version = "ledger-recognition-1." + revision, UpdatedAt = DateTimeOffset.UtcNow };
            // A conflicting column mapping cannot remain active for the same exact header layout.
            var rules = doc.Rules.Select(x => x.Id == id ? next : input.Decision == "Publish" && next.Rule.Kind == "columns" && x.Status == "Published" && x.Source == next.Source && x.Headers.SequenceEqual(next.Headers)
                ? x with { Status = "Withdrawn", Version = next.Version, UpdatedAt = next.UpdatedAt } : x).ToArray();
            await SaveAsync(doc with { Revision = revision, Rules = rules, Reviews = [.. doc.Reviews, new(id, input.Decision, input.Reason, actor, DateTimeOffset.UtcNow)] }, ct);
            return next;
        }
        finally { _gate.Release(); }
    }
    private static string Hash(string text) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(text)));
}
