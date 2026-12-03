using System.Text;
using eShop.StoreCommerce;

namespace eShop.WebApp.Services.Commerce;

internal static class WebListingAgreementText
{
    public static WebListingAgreementPreview Create(ListingEditTemplate template,ListingEditDraft draft,ListingServiceAgreement supplement)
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
        var text=new StringBuilder();
        text.AppendLine(draft.Title+" · 服务约定草稿");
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
        return new(draft.Title,sections,ruleLabel,template.Rule,supplement,text.ToString());

        WebListingAgreementSection ReadSection(string heading,string[] keys)
        {
            var items=new List<WebListingAgreementItem>();
            foreach(var key in keys)
            {
                var field=byKey[key];
                var value=draft.Fields.GetValueOrDefault(key);
                if(value is null && !field.Required)continue;
                items.Add(new(field.Label,value??"待填写"));
            }
            return new(heading,items.ToArray());
        }
    }
}

internal sealed record WebListingAgreementItem(string Label,string Value);
internal sealed record WebListingAgreementSection(string Title,WebListingAgreementItem[] Items)
{
    public WebListingAgreementCheck[] Checks { get; init; }=[];
}
internal sealed record WebListingAgreementCheck(string Title,string Measure,string Evidence);
internal sealed record WebListingAgreementPreview(string Title,WebListingAgreementSection[] Sections,
    string RuleLabel,string Rule,ListingServiceAgreement Supplement,string CopyText);
