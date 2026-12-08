using System.Net;

namespace eShop.Festivals;

public static class FestivalPresentation
{
    public static string Html(PlatformFestival item, int days, bool expanded = false)
    {
        PlatformFestivalRules.Validate(item);
        static string E(string? value) => WebUtility.HtmlEncode(value ?? "");
        var when = days == 0 ? "就在今天" : days < 0 ? "节日回顾" : $"还有 {days} 天";
        return $"""
            <details class="festival-creative theme-{item.Theme} font-{item.Typography} motion-{item.Animation}" {(expanded ? "open" : "")}>
            <summary aria-label="{E(item.Name)}，{when}，打开节日卡片"><span class="festival-glyph" aria-hidden="true">{PlatformFestivalRules.Glyph(item.Icon)}</span><strong>{E(item.Name)}</strong><span class="festival-count">{when}</span></summary>
            <section class="festival-float"><button type="button" class="festival-close" aria-label="关闭节日卡片">×</button>
            <span class="festival-eyebrow">{E(item.Date.ToString("yyyy/MM/dd"))} · {E(item.LunarText)}</span>
            <div class="festival-large-glyph" aria-hidden="true">{PlatformFestivalRules.Glyph(item.Icon)}</div>
            <h2>{E(string.IsNullOrWhiteSpace(item.Headline) ? item.Name + "，与街坊相遇" : item.Headline)}</h2><p>{E(item.Description)}</p>
            <a class="festival-invitation" href="/map?festivalSearch={Uri.EscapeDataString(item.SearchTerm)}">{E(item.Invitation)} <span aria-hidden="true">↗</span></a>
            <small>看看身边的店铺、好物与活动</small></section></details>
            """;
    }
    public static string PreviewHtml(PlatformFestival item, DateOnly today) => "<!doctype html><html lang='zh-CN'><meta charset='utf-8'><meta name='viewport' content='width=device-width,initial-scale=1'><style>" + Css +
        "body{margin:0;padding:14px;background:#f3f6f4}.festival-creative{display:block;width:100%}.festival-float{position:relative!important;inset:auto!important;width:auto!important;display:block!important}.festival-close{display:none}</style>" + Html(item, item.Date.DayNumber - today.DayNumber, true) + "</html>";
    public const string Css = """
        .festival-creative{--festival-ink:#225c48;--festival-paper:#eff8f1;--festival-accent:#caa357;position:relative;display:inline-block;color:var(--festival-ink);font:12px/1.4 system-ui,'Microsoft YaHei',sans-serif;max-width:100%;z-index:15}
        .festival-creative.theme-festive-red{--festival-ink:#982b32;--festival-paper:#fff2e8;--festival-accent:#d5a342}.festival-creative.theme-warm-gold{--festival-ink:#81511d;--festival-paper:#fff8df;--festival-accent:#bf8b30}.festival-creative.theme-winter-blue{--festival-ink:#285b81;--festival-paper:#edf8ff;--festival-accent:#8db8c9}
        .festival-creative summary{display:flex;align-items:center;gap:5px;cursor:pointer;white-space:nowrap;list-style:none;min-height:20px;outline-offset:3px}.festival-creative summary::-webkit-details-marker{display:none}.festival-creative summary strong{font-size:12px}.festival-count{font-size:11px;opacity:.85}.festival-glyph{display:inline-grid;place-items:center;width:18px;font-size:16px;line-height:1}
        .festival-float{box-sizing:border-box;position:absolute;top:calc(100% + 8px);right:0;width:min(310px,calc(100vw - 24px));padding:23px 22px 18px;background:radial-gradient(circle at 100% 0,color-mix(in srgb,var(--festival-accent) 20%,transparent),transparent 50%),var(--festival-paper);border:1px solid color-mix(in srgb,var(--festival-accent) 50%,transparent);border-radius:18px;box-shadow:0 12px 32px #173e3024;text-align:left;white-space:normal;z-index:80}.festival-close{position:absolute;right:8px;top:6px;width:28px;height:28px;border:0;border-radius:50%;background:transparent;color:inherit;font:22px/1 sans-serif;cursor:pointer}.festival-eyebrow{font-size:11px;opacity:.8}.festival-large-glyph{font-size:39px;margin:14px 0 8px}.festival-float h2{font:600 20px/1.55 system-ui,'Microsoft YaHei',sans-serif;margin:0 0 10px;color:inherit}.festival-creative.font-classic .festival-float h2{font-family:'FangSong','STSong','Songti SC',serif;letter-spacing:1px}.festival-float p{font:13px/1.85 system-ui,sans-serif;margin:0 0 16px;color:inherit;white-space:pre-wrap}.festival-invitation{display:flex;justify-content:space-between;gap:8px;align-items:center;padding:10px 12px;border-radius:10px;background:var(--festival-ink);color:white;text-decoration:none;font-size:13px}.festival-float small{display:block;margin-top:9px;font-size:10px;opacity:.75}
        .festival-creative.motion-glow .festival-glyph{animation:festival-glow 3s ease-in-out 3}.festival-creative.motion-float .festival-glyph{animation:festival-float 3s ease-in-out 3}@keyframes festival-glow{50%{filter:drop-shadow(0 0 4px var(--festival-accent))}}@keyframes festival-float{50%{transform:translateY(-2px)}}
        @media(prefers-reduced-motion:reduce){.festival-creative *{animation:none!important;transition:none!important}}
        """;
}
