using System.Net;
using System.Text.Encodings.Web;

namespace eShop.Chat;

public static class ContactInvitationPage
{
    private const string RawScript = """
document.querySelectorAll('[data-copy]').forEach(b=>b.onclick=async()=>{const input=document.getElementById(b.dataset.copy);try{await navigator.clipboard.writeText(input.value);document.getElementById('status').textContent='已复制，请粘贴到添加联系人入口。';}catch{input.focus();input.select();document.getElementById('status').textContent='请长按或按 Ctrl+C 复制选中的内容。';}});
        const expiry=document.querySelector('[data-expires]');if(expiry){const date=new Date(expiry.dataset.expires);function tick(){const left=Math.max(0,Math.ceil((date-Date.now())/1000));expiry.textContent=left?'有效期剩余 '+Math.ceil(left/60)+' 分钟 · '+date.toLocaleString():'邀请已过期，请对方获取有效名片。';if(!left){document.querySelector('[data-apply]')?.remove();document.querySelectorAll('[data-copy]').forEach(b=>b.disabled=true);}}tick();setInterval(tick,1000);}
""";
    private static string Script=>RawScript.ReplaceLineEndings("\n");
    public static string ContentSecurityPolicy => "default-src 'none'; style-src 'unsafe-inline'; script-src 'sha256-"+Convert.ToBase64String(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(Script)))+"'; base-uri 'none'; frame-ancestors 'none'; form-action 'self'";
    public static string Render(ContactInvitePreview? card,string code,string link,string? applyUrl=null,bool signedIn=false)
    {
        string E(string value)=>HtmlEncoder.Default.Encode(value);
        var title=card is null?"邀请已失效":"添加联系人";
        var content=card is null?"<p role=\"alert\">名片已过期或暂不可用，请对方重新获取有效名片。</p>":
            $"""
            <div class="avatar" aria-hidden="true">{E(System.Globalization.StringInfo.GetNextTextElement(card.Name.Length>0?card.Name:"人"))}</div>
            <h1>{E(card.Name)}</h1><p>邀请你添加为街商汇联系人</p>
            <p class="muted" data-expires="{card.ExpiresOnUtc.ToUniversalTime():O}">有效至 {card.ExpiresOnUtc.ToUniversalTime():yyyy-MM-dd HH:mm} UTC</p>
            <p class="rule">先核对名片，再申请添加；对方同意后，双方仍须核对设备才能私聊。</p>
            {(applyUrl is null?"":$"<a class=\"primary\" data-apply href=\"{E(applyUrl)}\">{(signedIn?"核对后申请添加":"登录后申请添加")}</a>")}
            <label>邀请链接<input readonly id="invite-link" value="{E(link)}" /></label>
            <button type="button" data-copy="invite-link">复制邀请链接</button>
            <details><summary>在 Android / Windows 客户端添加</summary><p>打开街商汇 → 站内私信 → 通讯录「＋」，粘贴邀请链接或名片码并识别，再核对申请。</p>
            <label>名片码<input readonly id="invite-code" value="{E(code)}" /></label><button type="button" data-copy="invite-code">复制名片码</button></details>
            <p class="muted">打开、复制或分享本页不会自动添加联系人，不代表平台担保或见证。</p><p role="status" id="status"></p>
            """;
        return $$$"""
        <!doctype html><html lang="zh-CN"><head><meta charset="utf-8"><meta name="viewport" content="width=device-width,initial-scale=1"><meta name="robots" content="noindex,nofollow,noarchive"><meta name="referrer" content="no-referrer"><title>{{{title}}} | 街商汇</title>
        <style>body{margin:0;background:#f0f5f1;color:#244334;font:14px/1.65 system-ui,sans-serif}main{box-sizing:border-box;margin:7vh auto;padding:28px 24px;width:min(440px,calc(100% - 24px));background:white;border:1px solid #d5e1d8;border-radius:16px}header{font-weight:600;color:#1b6847;margin-bottom:24px}h1{font-size:20px;overflow-wrap:anywhere;margin:12px 0 4px}.avatar{width:56px;height:56px;border-radius:50%;display:grid;place-items:center;background:#e0eee4;color:#205438;font-size:24px}.muted{font-size:12px;color:#61776b}.rule{padding:12px;background:#f0f7f2;border-radius:8px}a,button{box-sizing:border-box;display:inline-block;color:#195438;background:#f4f8f5;border:1px solid #c5d9cb;border-radius:8px;padding:10px 14px;margin:6px 6px 6px 0;text-decoration:none;font:inherit;cursor:pointer}.primary{display:block;text-align:center;background:#15563c;color:white}label{display:block;font-size:12px;margin-top:12px}input{box-sizing:border-box;width:100%;font:inherit;padding:10px;border:1px solid #ccdcd1;border-radius:6px;color:#344e40;background:white}summary{cursor:pointer}details{margin-top:16px}button:disabled{opacity:.5;cursor:default}a:focus-visible,button:focus-visible{outline:2px solid #167b4f;outline-offset:2px}@media(max-width:420px){main{margin:12px auto;padding:22px 18px}}</style></head>
        <body><main><header>街商汇 · 联系人邀请</header>{{{content}}}</main>
        <script>{{{Script}}}</script></body></html>
        """;
    }
}
