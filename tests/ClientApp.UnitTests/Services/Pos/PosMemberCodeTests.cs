using eShop.ClientApp.Services.Pos;

namespace ClientApp.UnitTests.Services.Pos;

[TestClass]
public sealed class PosMemberCodeTests
{
    [TestMethod]
    public void NormalizeHandlesScannerTerminatorAndLegacyCode()
    {
        Assert.AreEqual("MEMBER-001",PosMemberCode.Normalize(" member-001\r\n"));
        Assert.AreEqual("1234",PosMemberCode.Normalize("１２３４"));
    }

    [TestMethod]
    [DataRow("")]
    [DataRow("https://example.test/member")]
    [DataRow("会员-123")]
    [DataRow("ABC\u0001")]
    [DataRow("12345678901234567890123456789012345678901")]
    public void InvalidMemberInputIsRejected(string value)=>
        Assert.ThrowsExactly<FormatException>(()=>PosMemberCode.Normalize(value));

    [TestMethod]
    [DataRow("M-0123456789ABCDEF0123456789ABCD",false,true)]
    [DataRow(" m-0123456789abcdef0123456789abcd\r\n",false,true)]
    [DataRow("6901234567890",false,false)]
    [DataRow("MEMBER-001",false,false)]
    [DataRow("MEMBER-001",true,true)]
    [DataRow("6901234567890",true,true)]
    [DataRow("M-0123456789ABCDEF0123456789ABCX",false,false)]
    public void ExplicitMemberScanNeverFallsThroughToProduct(string value,bool memberOnly,bool expected)=>
        Assert.AreEqual(expected,new PosScanFrame(value,memberOnly).IsMember);

    [TestMethod]
    public void SummaryDoesNotExposeCompleteMemberCode()
    {
        Assert.AreEqual("***ABCD",PosMemberCode.Mask("M-0123456789ABCDEF0123456789ABCD"));
        Assert.AreEqual("****",PosMemberCode.Mask("1234"));
    }

    [TestMethod]
    public void RepeatedCurrentLegacyMemberStaysInMemberRoute()
    {
        Assert.IsTrue(new PosScanFrame(" pos-member-20261123 ").IsMemberFor("POS-MEMBER-20261123"));
        Assert.IsFalse(new PosScanFrame("6901234567890").IsMemberFor("POS-MEMBER-20261123"));
        Assert.IsFalse(new PosScanFrame("POS-MEMBER-20261123").IsMemberFor(null));
        Assert.IsFalse(new PosScanFrame("OTHER-MEMBER").IsMemberFor("POS-MEMBER-20261123"));
    }
}
