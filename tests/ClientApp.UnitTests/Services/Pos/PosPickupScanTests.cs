using eShop.ClientApp.Services.Pos;

namespace ClientApp.UnitTests.Services.Pos;

[TestClass]
public sealed class PosPickupScanTests
{
    private const string Code="PICKUP:1:0123456789abcdef0123456789abcdef";
    [TestMethod]
    public void HardwareLowerCaseAndTerminatorAreNormalized()=>
        Assert.AreEqual(Code,PosPickupCode.Normalize("pickup:01:0123456789ABCDEF0123456789ABCDEF\r\n"));
    [TestMethod]
    [DataRow("PICKUP:0:0123456789abcdef0123456789abcdef")]
    [DataRow("PICKUP:1:short")]
    [DataRow("PICKUP:1:0123456789abcdef0123456789abcdeg")]
    [DataRow("PICKUP:1:0123456789abcdef0123456789abcdef:extra")]
    public void MalformedPickupNeverBecomesAProduct(string value)
    {Assert.IsTrue(PosPickupCode.IsPickup(value));Assert.ThrowsExactly<FormatException>(()=>PosPickupCode.Normalize(value));}
    [TestMethod]
    public void RepeatedFramesNeverConfirmOrReplacePendingDelivery()
    {
        var state=new PosPickupScanSession();Assert.IsTrue(state.TryOpen(Code));var version=state.Version;
        Assert.IsFalse(state.TryOpen(Code));Assert.IsFalse(state.TryOpen(Code.Replace(":1:",":2:")));
        Assert.IsFalse(state.Confirming);Assert.AreEqual(Code,state.Code);
        Assert.IsTrue(state.TryConfirm(version));Assert.IsFalse(state.TryConfirm(version));Assert.IsFalse(state.TryOpen(Code));
    }
    [TestMethod]
    public void ClosingOrChangingScopeInvalidatesLateConfirmation()
    {
        var state=new PosPickupScanSession();state.TryOpen(Code);var old=state.Version;state.Clear();
        Assert.IsFalse(state.TryConfirm(old));state.TryOpen(Code);Assert.IsFalse(state.TryConfirm(old));
        Assert.IsTrue(state.TryConfirm(state.Version));
    }
}
