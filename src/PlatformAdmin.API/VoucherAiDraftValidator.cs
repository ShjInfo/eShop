using System.Globalization;
using System.Text.Json;
using eShop.Platform.AI;

namespace eShop.PlatformAdmin.API;

// Model output is a proposal, never a command. Validation does not write to any business table.
internal static class VoucherAiDraftValidator
{
    internal static VoucherAiDraft? Read(string text,OpeningAiContext context,string facts,string[] questions,out string notice)
    {
        notice="信息不足时先补充事实，本次没有可填入的更正草稿。";
        try
        {
            using var output=JsonDocument.Parse(text);
            if(!output.RootElement.TryGetProperty("draft",out var raw)||raw.ValueKind==JsonValueKind.Null)return null;
            if(questions.Length>0){notice="仍有待确认事实，先回答问题后重新生成草稿。";return null;}
            var draft=raw.Deserialize<VoucherAiDraft>(new JsonSerializerOptions {PropertyNameCaseInsensitive=true});
            using var snapshot=JsonDocument.Parse(context.Json);var root=snapshot.RootElement;
            if(!Get(root,"canRequestClassificationReview").GetBoolean())return Reject("本凭证不满足科目重分类申请条件，请回原业务核查。",out notice);
            if(draft is null)return Reject("模型未提供完整的字段草稿，请重新生成。",out notice);
            if(string.IsNullOrWhiteSpace(draft.Reason)||draft.Reason.Length>500)return Reject("草稿缺少更正原因或超过500字，请重新生成。",out notice);
            if(string.IsNullOrWhiteSpace(draft.Evidence)||draft.Evidence.Length>400)return Reject("草稿缺少核查依据或超过400字，请重新生成。",out notice);
            if(draft.Lines is not {Length:>=2 and <=8})return Reject("草稿须包含2至8条结构化差额分录，请重新生成。",out notice);
            if(!DateOnly.TryParseExact(draft.PostingDate,"yyyy-MM-dd",CultureInfo.InvariantCulture,DateTimeStyles.None,out var date)
                ||date>DateOnly.FromDateTime(DateTime.UtcNow.AddHours(8))
                ||!Get(root,"periods").EnumerateArray().Any(p=>Get(p,"Year").GetInt32()==date.Year&&Get(p,"Month").GetInt32()==date.Month&&Get(p,"Status").GetInt32()==0))
                return Reject("建议日期不在已建立的开放期间内，不能填入。",out notice);
            var allowed=Get(root,"availableNonFundAccounts").EnumerateArray().Select(a=>Get(a,"AccountCode").GetString()).ToHashSet(StringComparer.Ordinal);
            if(draft.Lines.Any(l=>l is null||string.IsNullOrWhiteSpace(l.AccountCode)||!allowed.Contains(l.AccountCode)
                ||new[]{"1001","1002","1012"}.Any(p=>l.AccountCode.StartsWith(p,StringComparison.Ordinal))
                ||l.Debit<0||l.Credit<0||(l.Debit==0)==(l.Credit==0)||decimal.Round(l.Debit,4)!=l.Debit||decimal.Round(l.Credit,4)!=l.Credit
                ||l.Summary?.Length>200))return Reject("草稿含无效科目、资金科目或不合规金额，不能填入。",out notice);
            var debit=draft.Lines.Sum(l=>l.Debit);var credit=draft.Lines.Sum(l=>l.Credit);
            if(debit<=0||debit!=credit||debit>Get(root,"TotalDebit").GetDecimal())
                return Reject("草稿借贷不平或超过原凭证金额，不能填入。",out notice);
            var changes=draft.Lines.GroupBy(l=>l.AccountCode).ToDictionary(g=>g.Key,g=>g.Sum(l=>l.Debit-l.Credit));
            if(changes.Values.Count(value=>value!=0)<2)return Reject("草稿没有形成有效的科目重分类，不能填入。",out notice);
            var original=Get(root,"entries").EnumerateArray().GroupBy(l=>Get(l,"AccountCode").GetString()!)
                .ToDictionary(g=>g.Key,g=>g.Sum(l=>Get(l,"Debit").GetDecimal()-Get(l,"Credit").GetDecimal()));
            var reversesOriginal=false;
            foreach(var change in changes.Where(c=>original.ContainsKey(c.Key)&&original[c.Key]!=0&&c.Value!=0))
            {
                var old=original[change.Key];
                if(Math.Sign(old)==Math.Sign(change.Value)||Math.Abs(change.Value)>Math.Abs(old))
                    return Reject("草稿未正确冲回原科目或冲回金额超过原分录，不能填入。",out notice);
                reversesOriginal=true;
            }
            if(!reversesOriginal)return Reject("草稿没有对应冲回原凭证的非资金科目，不能填入。",out notice);
            notice="草稿已通过科目、借贷与开放期间检查；填入不代表已复核或已入账。";
            return draft with {Evidence=$"操作员事实描述（待独立复核）：{facts}\nAI 核查建议：{draft.Evidence}"};
        }
        catch(Exception e) when(e is JsonException or InvalidOperationException or KeyNotFoundException or OverflowException or FormatException)
        {return Reject("草稿格式或上下文校验未通过，本次不能填入。",out notice);}
    }
    private static JsonElement Get(JsonElement value,string name)=>value.EnumerateObject().First(p=>p.Name.Equals(name,StringComparison.OrdinalIgnoreCase)).Value;
    private static VoucherAiDraft? Reject(string reason,out string notice){notice=reason;return null;}
}
