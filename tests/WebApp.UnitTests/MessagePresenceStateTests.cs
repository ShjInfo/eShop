using eShop.WebApp.Services.Commerce;

namespace eShop.WebApp.UnitTests;

[TestClass]
public sealed class MessagePresenceStateTests
{
    [TestMethod]
    public void MissingHeartbeatIsUnknownRatherThanOffline()
    {
        var value=WebMessagePresence.Display(null);
        Assert.AreEqual("unknown",value.State);Assert.IsNull(value.Elapsed);
    }

    [TestMethod]
    [DataRow(0,"online",null)]
    [DataRow(74,"online",null)]
    [DataRow(76,"offline","1分钟前")]
    [DataRow(300,"offline","5分钟前")]
    [DataRow(3600,"offline","1小时前")]
    [DataRow(86400,"offline","1天前")]
    public void HeartbeatAgeProducesOnlineOrRelativeOfflineLabel(int seconds,string state,string? elapsed)
    {
        var value=WebMessagePresence.Display(DateTime.UtcNow.AddSeconds(-seconds));
        Assert.AreEqual(state,value.State);Assert.AreEqual(elapsed,value.Elapsed);
    }
}
