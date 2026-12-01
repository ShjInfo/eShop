using System.Text.RegularExpressions;
using eShop.Chat;

namespace eShop.PlatformAdmin.API;

// Recognition produces editable candidates; it never changes an order or completes a missing field.
public static class ChatAddressRules
{
    private static MatchCollection Matches(string value,string pattern)=>Regex.Matches(value,pattern,RegexOptions.CultureInvariant,TimeSpan.FromMilliseconds(100));
    public static (ChatAddressFields Fields,string Warning) Extract(string text)
    {
        using(var rules=typeof(ChatAddressRules).Assembly.GetManifestResourceStream("PlatformAdmin.API.AiRules.chat-address.rules.json")??throw new ShopRegistrationException("地址识别规则缺失，请手工核对。",503))
        {using var document=System.Text.Json.JsonDocument.Parse(rules);if(document.RootElement.GetProperty("schemaVersion").GetInt32()!=1)throw new ShopRegistrationException("地址识别规则无效。",503);}
        text=(text??"").Normalize().Replace('\r','\n');
        if(text.Length>12000)throw new ShopRegistrationException("识别文字过长，请选择单条收货信息。",400);
        text=Regex.Replace(text,@"(?<=[\p{IsCJKUnifiedIdeographs}]) +(?=[\p{IsCJKUnifiedIdeographs}])","",RegexOptions.CultureInvariant,TimeSpan.FromMilliseconds(100));
        var phones=Matches(text,@"(?<!\d)(?:\+?86[ -]?)?1[3-9]\d{9}(?!\d)");
        var phone=phones.Count==1?phones[0].Value:"";
        var recipient=Matches(text,@"(?:收货人|收件人|联系人|姓名)\s*[:：]?\s*([^\s,，;；:：\d]{1,30})");
        var name=recipient.Count==1?recipient[0].Groups[1].Value:"";
        var address=Matches(text,@"(?:收货地址|收件地址|详细地址|地址)\s*[:：]?\s*([^\n]+)");
        var location=address.Count==1?address[0].Groups[1].Value.Trim():"";
        if(phones.Count==1)
        {
            var before=text[..phones[0].Index].Trim(' ',',','，',';','；','\n');
            if(name.Length==0&&Regex.IsMatch(before,@"^[\p{L}·]{2,30}$",RegexOptions.CultureInvariant,TimeSpan.FromMilliseconds(100)))name=before;
            if(location.Length==0)
            {
                var after=text[(phones[0].Index+phones[0].Length)..].Trim(' ',',','，',';','；','\n');
                if(Regex.IsMatch(after,@"^[\p{L}\d].{5,999}$",RegexOptions.Singleline,TimeSpan.FromMilliseconds(100))&&!after.Contains("地址"))location=after;
            }
        }
        // Stop a labelled address before another labelled field, instead of copying a second recipient.
        location=Regex.Split(location,@"(?:收货人|收件人|联系人|姓名|电话|手机)\s*[:：]",RegexOptions.CultureInvariant,TimeSpan.FromMilliseconds(100))[0].Trim(' ',',','，',';','；');
        var warnings=new List<string>();
        if(phones.Count>1||recipient.Count>1||address.Count>1)warnings.Add("发现多组信息，请只保留本次订单的收货人和地址");
        if(name.Length==0)warnings.Add("请补充收件人");if(phone.Length==0)warnings.Add("请核对联系电话");if(location.Length==0)warnings.Add("请补充完整地址");
        warnings.Add("识别仅生成候选，请逐项核对；确认后仅用于你选择的未发货订单");
        return(new(name,phone,location),string.Join("；",warnings)+"。");
    }
    public static ChatAddressFields Validate(ChatAddressFields? fields)
    {
        if(fields is null)throw new ShopRegistrationException("请核对收货信息。",400);
        var value=new ChatAddressFields((fields.Recipient??"").Trim(),(fields.Phone??"").Trim(),(fields.Address??"").Trim());
        if(value.Recipient.Length is <1 or >100||value.Phone.Length is <6 or >30||value.Phone.Count(char.IsDigit)<6||value.Address.Length is <6 or >1000||
            !Regex.IsMatch(value.Phone,@"^\+?[\d ()-]{6,30}$",RegexOptions.CultureInvariant,TimeSpan.FromMilliseconds(100))||
            (value.Recipient+value.Phone+value.Address).Any(char.IsControl))
            throw new ShopRegistrationException("请填写收件人、有效电话和完整收货地址。",400);
        return value;
    }
}
