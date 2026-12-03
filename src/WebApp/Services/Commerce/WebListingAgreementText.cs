using System.Text;
using eShop.StoreCommerce;

namespace eShop.WebApp.Services.Commerce;

internal static class WebListingAgreementText
{
    public static string Format(ListingEditTemplate template,ListingEditDraft draft,ListingServiceAgreement supplement)
    {
        var layout=template.Agreement!;
        var byKey=template.Fields.ToDictionary(f=>f.Key,StringComparer.Ordinal);
        var text=new StringBuilder();
        text.AppendLine(draft.Title+" · 服务约定草稿");
        text.AppendLine("办理方式　"+template.Mode);
        AppendFields("一、做什么",layout.ScopeFields);
        AppendFields("二、怎么算",layout.PricingFields);
        AppendFields("三、怎么验收",layout.DeliveryFields);
        foreach(var checkpoint in layout.Checkpoints)
        {
            var evidence=byKey[ListingAgreementLayout.EvidencePrefix+checkpoint.Key];
            var method=draft.Fields.GetValueOrDefault(evidence.Key)
                ??(evidence.Options is [var fixedMethod]?fixedMethod:"待填写");
            text.AppendLine().AppendLine(checkpoint.Name).AppendLine("核对　"+checkpoint.Measure).AppendLine("凭据　"+method);
        }
        text.AppendLine().AppendLine("平台交易规则").AppendLine(template.Rule);
        text.AppendLine().AppendLine("四、补充条款").AppendLine(supplement.Title).Append(supplement.Body);
        return text.ToString();

        void AppendFields(string heading,string[] keys)
        {
            text.AppendLine().AppendLine(heading);
            foreach(var key in keys)
            {
                var field=byKey[key];
                var value=draft.Fields.GetValueOrDefault(key);
                if(value is null && !field.Required)continue;
                text.AppendLine(field.Label+"　"+(value??"待填写"));
            }
        }
    }
}
