using eShop.Festivals;
namespace ClientApp.UnitTests.Services;
[TestClass]
public sealed class PlatformFestivalTests
{
    private static PlatformFestival Winter => new(Guid.NewGuid(),"冬至",new(2026,12,22),"传统民俗","节气·冬至","北方吃饺子、南方吃汤圆",Theme:"winter-blue",Icon:"snow",Headline:"一碗暖意，共度冬至");
    [TestMethod]
    public void UsesBeijingDateRealCountdownAndConfiguredWindowOnly()
    {
        var item=Winter;
        var display=PlatformFestivalRules.Display([item],new(2026,12,21,16,1,0,TimeSpan.Zero));
        Assert.AreEqual(new DateOnly(2026,12,22),display.Today);Assert.AreEqual(0,display.DaysLeft);
        Assert.IsNull(PlatformFestivalRules.Display([item with{Enabled=false}],display.ServerNow).Festival);
        Assert.IsNull(PlatformFestivalRules.Display([item],new(2026,12,23,0,0,0,TimeSpan.FromHours(8))).Festival);
        Assert.IsNull(PlatformFestivalRules.Display([item with{LeadDays=3}],new(2026,11,28,0,0,0,TimeSpan.Zero)).Festival);
    }
    [TestMethod]
    public void CreativeUsesPresetsEscapesTextAndHonorsReducedMotion()
    {
        var item=Winter with{Headline="<script>alert(1)</script>",Description="<img onerror=alert(1)>"};
        var html=FestivalPresentation.Html(item,24);
        Assert.DoesNotContain("<script>",html);Assert.Contains("&lt;script&gt;",html);
        Assert.Contains("prefers-reduced-motion",FestivalPresentation.Css);
        Assert.ThrowsExactly<ArgumentException>(()=>PlatformFestivalRules.Validate(item with{Theme="red;position:fixed"}));
        Assert.ThrowsExactly<ArgumentException>(()=>PlatformFestivalRules.Validate(item with{LeadDays=-1}));
        Assert.ThrowsExactly<ArgumentException>(()=>PlatformFestivalRules.Validate(item with{Invitation=null!}));
    }
}
