namespace eShop.ShopCards;

public sealed record ShopCardTemplate(string Id, string Name, string Family, string Accent, string Background, string Motif, string? Artwork = null);
public static class ShopCardTemplates
{
    public static readonly ShopCardTemplate[] All = [
        new("spring","春日","四季","#477b39","#edf7e7","❀"),
        new("summer","夏日","四季","#997018","#fff7df","☀"),
        new("autumn","秋日","四季","#975020","#fff0df","❧"),
        new("winter","冬日","四季","#34668c","#edf5fc","❄"),
        new("festival-red","节日红","节庆","#ad3028","#fff0e9","✦"),
        new("plain-white","素白","日常","#405348","#ffffff",""),
        new("plain-cyan","素青","日常","#267970","#e9f7f4",""),
        new("art-spring","春花","图片·四季","#477b39","#fffdf5","","/images/card-templates/spring.png"),
        new("art-summer","夏叶","图片·四季","#997018","#fff7df","","/images/card-templates/summer.png"),
        new("art-autumn","秋枫","图片·四季","#975020","#fff0df","","/images/card-templates/autumn.png"),
        new("art-winter","冬雪","图片·四季","#34668c","#edf5fc","","/images/card-templates/winter.png"),
        new("art-festival-red","节日红花色","图片·节庆","#ad3028","#fff0e9","","/images/card-templates/festival.png"),
        new("art-plain-white","素白纹理","图片·日常","#405348","#ffffff","","/images/card-templates/white.png"),
        new("art-plain-cyan","素青水纹","图片·日常","#267970","#e9f7f4","","/images/card-templates/cyan.png")
    ];
    public static bool Contains(string? id) => All.Any(t => t.Id == id);
}
public sealed record ShopCardStyle(string TemplateId = "plain-white", long Revision = 0);
public sealed record CommunityCardTheme(string TemplateId, DateTimeOffset StartsAt, DateTimeOffset EndsAt);
