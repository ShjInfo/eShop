using eShop.ClientApp.Services.PersonalLedger;

namespace ClientApp.UnitTests.Services;

[TestClass]
public sealed class PersonalLedgerSmsTests
{
    [TestMethod]
    public void SmsSeparatesTransactionFromBalanceAndNormalizesDuplicateWhitespace()
    {
        const string text = "【中国工商银行】您尾号1234卡于11月24日15:30在社区超市消费人民币123.45元，余额2,000.00元。";
        var now = new DateTime(2026, 11, 24);
        var draft = LedgerSmsParser.Parse(text, now);
        Assert.AreEqual(123.45m, draft.Entry.Amount);
        Assert.AreEqual("社区超市", draft.Entry.Counterparty);
        Assert.AreEqual("支出", draft.Entry.Direction);
        Assert.AreEqual(new DateTime(2026, 11, 24, 15, 30, 0), draft.Entry.OccurredAt);
        Assert.AreEqual(draft.Entry.Id, LedgerSmsParser.Parse(text.Replace("卡于", "卡\n 于"), now).Entry.Id);
        Assert.IsFalse(draft.Entry.Note.Contains("2,000"));
    }

    [TestMethod]
    public void SmsRejectsCodesUnfinishedTransactionsAndAmbiguousAmounts()
    {
        var now = new DateTime(2026, 11, 24);
        Assert.ThrowsExactly<FormatException>(() => LedgerSmsParser.Parse("验证码123456，用于支付100元。", now));
        Assert.ThrowsExactly<FormatException>(() => LedgerSmsParser.Parse("消费失败人民币100元，余额200元。", now));
        Assert.ThrowsExactly<FormatException>(() => LedgerSmsParser.Parse("您的余额是人民币200元。", now));
        Assert.ThrowsExactly<FormatException>(() => LedgerSmsParser.Parse("本月累计消费人民币200元。", now));
        Assert.ThrowsExactly<FormatException>(() => LedgerSmsParser.Parse("消费人民币10元，支付人民币20元。", now));
        var missingDate = LedgerSmsParser.Parse("【招商银行】信用卡消费人民币12.30元，可用额度2000元。", now);
        Assert.AreEqual(12.30m, missingDate.Entry.Amount);
        Assert.IsTrue(missingDate.Warnings.Any(x => x.Contains("未识别日期")));
    }

    [TestMethod]
    public void SmsYearBoundaryRefundAndCreditRepaymentNeedCorrectDirection()
    {
        var now = new DateTime(2026, 1, 1);
        Assert.AreEqual(new DateTime(2025, 12, 31), LedgerSmsParser.Parse("12月31日消费人民币10元。", now).Entry.OccurredAt);
        Assert.AreEqual("收入", LedgerSmsParser.Parse("2026-01-01退款人民币10.00元，余额500元。", now).Entry.Direction);
        Assert.AreEqual("不计收支", LedgerSmsParser.Parse("2026-01-01信用卡还款人民币100.00元。", now).Entry.Direction);
    }
}
