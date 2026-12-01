using eShop.ClientApp.Services.Pos;
using eShop.Shop.API;

namespace ClientApp.UnitTests.Services.Pos;

[TestClass]
public sealed class PosTerminalPreferencesTests
{
    [TestMethod]
    public void SamePhoneDoesNotRestoreAnotherCashiersTerminal()
    {
        var scope=new PosSaleScope(1,Guid.NewGuid());
        var saved=new Dictionary<string,string>{{PosTerminalPreferences.Key(false,scope),"terminal-a"}};
        Assert.IsFalse(saved.ContainsKey(PosTerminalPreferences.Key(false,scope with{Cashier=Guid.NewGuid()})));
        Assert.IsFalse(saved.ContainsKey(PosTerminalPreferences.Key(false,scope with{ShopId=2})));
        Assert.IsFalse(saved.ContainsKey(PosTerminalPreferences.Key(true,scope)));
        Assert.AreEqual("terminal-a",saved[PosTerminalPreferences.Key(false,scope)]);
    }

    [TestMethod]
    public void AnonymousOrMissingShopCannotGetAPreferenceKey()
    {
        Assert.ThrowsExactly<InvalidOperationException>(()=>PosTerminalPreferences.Key(false,new(1,Guid.Empty)));
        Assert.ThrowsExactly<InvalidOperationException>(()=>PosTerminalPreferences.Key(false,new(0,Guid.NewGuid())));
    }
}
