using System.Text;
using System.Text.RegularExpressions;
using eShop.StoreCommerce;

namespace eShop.WebApp.Services.Commerce;

internal static class WebListingAgreementText
{
    public static WebListingAgreementPreview Create(ListingEditTemplate template,ListingEditDraft draft,ListingServiceAgreement supplement,string shopName,
        bool showSampleCurrency)
    {
        var layout=template.Agreement!;
        var byKey=template.Fields.ToDictionary(f=>f.Key,StringComparer.Ordinal);
        var checks=layout.Checkpoints.Select(checkpoint=>
        {
            var evidence=byKey[ListingAgreementLayout.EvidencePrefix+checkpoint.Key];
            var method=draft.Fields.GetValueOrDefault(evidence.Key)
                ??(evidence.Options is [var fixedMethod]?fixedMethod:"待填写");
            return new WebListingAgreementCheck(checkpoint.Name,checkpoint.Measure,method);
        }).ToArray();
        WebListingAgreementSection[] sections=[
            ReadSection("做什么",layout.ScopeFields),
            ReadSection("怎么算",layout.PricingFields),
            ReadSection("怎么验收",layout.DeliveryFields) with {Checks=checks}
        ];
        var version=$"草稿 {draft.Revision} / 补充条款 {supplement.Revision}";
        var prompts=Regex.Matches(supplement.Body,"【[^】\r\n]+】").Select(match=>match.Value).ToArray();
        var overview=template.Code=="S25"
            ?RentalSummary()
            :sections[1].Items.Take(4).ToArray();
        var text=new StringBuilder();
        text.AppendLine(draft.Title+" · 服务约定草稿");
        text.AppendLine("版本　"+version).AppendLine("服务店铺　"+shopName);
        if(template.DraftOnly)text.AppendLine("仅供核对服务方案，暂未开放线上办理。");
        text.AppendLine((template.DraftOnly?"拟办理方式":"办理方式")+"　"+template.Mode);
        foreach(var section in sections)
        {
            text.AppendLine().AppendLine(section.Title);
            foreach(var item in section.Items)text.AppendLine(item.Label+"　"+item.Value);
        }
        foreach(var check in checks)
            text.AppendLine().AppendLine(check.Title).AppendLine("核对　"+check.Measure).AppendLine("凭据　"+check.Evidence);
        var ruleLabel=template.DraftOnly?"拟验收及售后规则":"平台交易规则";
        text.AppendLine().AppendLine(ruleLabel).AppendLine(template.Rule);
        text.AppendLine().AppendLine("补充条款").AppendLine(supplement.Title).Append(supplement.Body);
        return new(draft.Title,sections,ruleLabel,template.Rule,supplement,text.ToString(),version,draft.UpdatedAt,
            draft.MissingFields,prompts,overview);

        WebListingAgreementSection ReadSection(string heading,string[] keys)
        {
            var items=new List<WebListingAgreementItem>();
            foreach(var key in keys)
            {
                var field=byKey[key];
                var value=ReadValue(key);
                if(value is null && !field.Required)continue;
                items.Add(new(field.Label,value??"待填写"));
            }
            return new(heading,items.ToArray());
        }

        string? ReadValue(string key)
        {
            var value=draft.Fields.GetValueOrDefault(key);
            return value is not null&&showSampleCurrency&&byKey[key].Kind=="money"?"¥"+value:value;
        }

        WebListingAgreementItem[] RentalSummary()
        {
            var days=draft.Fields.GetValueOrDefault("rental_days");
            var handover=draft.Fields.GetValueOrDefault("handover")?.Trim();
            var lines=handover?.Split('\n',StringSplitOptions.TrimEntries|StringSplitOptions.RemoveEmptyEntries)??[];
            WebListingAgreementItem[] timing=lines is [var issue,var returned]
                &&issue.StartsWith("交付：",StringComparison.Ordinal)&&returned.StartsWith("归还：",StringComparison.Ordinal)
                &&issue.Length>3&&returned.Length>3
                ?[new("交付",issue[3..].Trim()),new("归还",returned[3..].Trim())]
                :[new("交付与归还",handover??"待填写")];
            return [new("约定租期",days is null?"待填写":$"{days} 天","rental_days"),
                new("租期租金",ReadValue("rental_fee")??"待填写","rental_fee"),
                new("可退押金",ReadValue("deposit")??"待填写","deposit"),..timing];
        }
    }
}

internal sealed record WebListingAgreementItem(string Label,string Value,string? Key=null);
internal sealed record WebListingAgreementSection(string Title,WebListingAgreementItem[] Items)
{
    public WebListingAgreementCheck[] Checks { get; init; }=[];
}
internal sealed record WebListingAgreementCheck(string Title,string Measure,string Evidence);
internal sealed record WebListingAgreementPreview(string Title,WebListingAgreementSection[] Sections,
    string RuleLabel,string Rule,ListingServiceAgreement Supplement,string CopyText,string Version,DateTime DraftUpdatedAt,
    string[] MissingFields,string[] SupplementPrompts,WebListingAgreementItem[] Overview);
