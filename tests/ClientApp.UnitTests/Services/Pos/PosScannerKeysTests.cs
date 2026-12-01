using eShop.ClientApp.Services.Pos;

namespace ClientApp.UnitTests.Services.Pos;

[TestClass]
public sealed class PosScannerKeysTests
{
    private static long Alt(PosScannerKeys scanner,string digits,long time)
    {
        scanner.Push(18,false,time++);
        foreach(var digit in digits)
        {scanner.Push(96+digit-'0',false,time++);scanner.Push(96+digit-'0',true,time++);}
        scanner.Push(18,true,time++);return time;
    }

    [TestMethod]
    public void RecordedQx119AltSequencePreservesEveryCharacter()
    {
        var scanner=new PosScannerKeys();long time=0;
        scanner.Push(0x90,false,time++);scanner.Push(0x90,true,time++);
        foreach(var code in new[]{80,79,83,45,77,69,77,66,69,82,45,50,48,50,54,49,49,50,51})
            time=Alt(scanner,code.ToString(),time);
        Assert.AreEqual("POS-MEMBER-20261123",scanner.Push(13,false,time++));
        Assert.IsNull(scanner.Push(13,true,time++));
        scanner.Push(0x90,false,time++);
        Assert.IsNull(scanner.Push(13,false,time++));
    }

    [TestMethod]
    public void StandardKeyboardRespectsShiftAndRepeatedDigits()
    {
        var scanner=new PosScannerKeys();long time=0;
        scanner.Push(0x10,false,time++);scanner.Push('M',false,time++);
        scanner.Push('M',true,time++);scanner.Push(0x10,true,time++);
        scanner.Push(0xBD,false,time++);
        scanner.Push('1',false,time++);scanner.Push('1',true,time++);scanner.Push('1',false,time++);
        Assert.AreEqual("M-11",scanner.Push(13,false,time++));
    }

    [TestMethod]
    public void TwoScansAreSeparateFrames()
    {
        var scanner=new PosScannerKeys();long time=0;
        time=Alt(scanner,"80",time);Assert.AreEqual("P",scanner.Push(13,false,time++));
        time=Alt(scanner,"79",time);Assert.AreEqual("O",scanner.Push(13,false,time++));
    }

    [TestMethod]
    public void InterruptedFrameIsRejectedUntilEnter()
    {
        var scanner=new PosScannerKeys();scanner.Push('1',false,0);
        scanner.Push('2',false,2000);Assert.IsNull(scanner.Push(13,false,2001));
        scanner.Push('3',false,2002);Assert.AreEqual("3",scanner.Push(13,false,2003));
    }

    [TestMethod]
    public void ContextResetDiscardsOldCharacters()
    {
        var scanner=new PosScannerKeys();scanner.Push('1',false,0);scanner.Reset();
        scanner.Push('2',false,1);Assert.AreEqual("2",scanner.Push(13,false,2));
    }

    [TestMethod]
    [DataRow("")]
    [DataRow("13")]
    [DataRow("99999")]
    public void MalformedOrControlAltSequenceCannotProducePartialFrame(string digits)
    {
        var scanner=new PosScannerKeys();scanner.Push('1',false,0);
        var time=Alt(scanner,digits,1);scanner.Push('2',false,time++);
        Assert.IsNull(scanner.Push(13,false,time));
    }

    [TestMethod]
    public void OversizedFrameIsRejectedRatherThanTruncated()
    {
        var scanner=new PosScannerKeys();long time=0;
        for(var i=0;i<=PosBarcode.MaximumLength;i++)scanner.Push('1',false,time++);
        Assert.IsNull(scanner.Push(13,false,time));
    }

    [TestMethod]
    public void CapsLockIsAppliedOnlyToOrdinaryLetters()
    {
        var scanner=new PosScannerKeys();scanner.Push('A',false,0,true);
        Assert.AreEqual("A",scanner.Push(13,false,1));
        scanner.Push(0x10,false,2);scanner.Push('A',false,3,true);
        Assert.AreEqual("a",scanner.Push(13,false,4));
    }

    [TestMethod]
    public void DelayedLegacyEnterIsOwnedUntilManualKeyboardTakesOver()
    {
        var scanner=new PosScannerKeys();scanner.Push('1',false,0);
        Assert.AreEqual("1",scanner.Push(13,false,1));
        Assert.IsTrue(scanner.OwnsTextSubmission);
        scanner.DiscardFrame(); // A request can temporarily disable or unfocus the field.
        Assert.IsTrue(scanner.OwnsTextSubmission);
        scanner.Reset(); // Another keyboard presses a key, or the sale context is reset.
        Assert.IsFalse(scanner.OwnsTextSubmission);
    }
}
