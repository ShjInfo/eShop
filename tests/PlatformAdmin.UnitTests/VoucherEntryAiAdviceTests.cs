using eShop.PlatformAdmin.API;

namespace PlatformAdmin.UnitTests;

[TestClass]
public sealed class VoucherEntryAiAdviceTests
{
    private const string Capital = """
        {"entry":{"summary":"股东出资到账","lines":[{"accountCode":"1002","debit":1000,"credit":0},{"accountCode":"3101","debit":0,"credit":1000}]}}
        """;

    private static readonly OpeningAiContext Context = new("""{"accounts":[{"code":"1002"},{"code":"3101"}]}""", 0);

    [TestMethod]
    public void EntryUsesOnlyItsOwnPublishedRules()
    {
        CollectionAssert.AreEquivalent(new[] { "SCOPE", "VOUCHER_ENTRY_FACTS", "VOUCHER_ENTRY_ACCOUNTS", "VOUCHER_ENTRY_REVIEW" },
            AiGuidanceRules.For("voucher-entry").Select(rule => rule.Id).ToArray());
    }

    [TestMethod]
    public void CapitalNeedsExplicitNatureAndAvailableBalancedAccounts()
    {
        const string confirmed = "股东出资1000元已到账，计划买电脑";
        Assert.IsNotNull(VoucherEntryAiAdvice.Read(Capital, Context, confirmed));
        Assert.IsNull(VoucherEntryAiAdvice.Read(Capital, Context, "我的个人账户转到公司公户1000元，用于买电脑"));
        Assert.IsNull(VoucherEntryAiAdvice.Read(Capital, Context, "收到1000元，但不确定是不是出资"));
        Assert.IsNull(VoucherEntryAiAdvice.Read(Capital, Context, "股东出资1000万元已到账"));
        Assert.IsNull(VoucherEntryAiAdvice.Read(Capital, Context, "股东出资1000美元已到账"));
        Assert.IsNull(VoucherEntryAiAdvice.Read(Capital.Replace("\"credit\":1000", "\"credit\":999"), Context, confirmed));
        Assert.IsNull(VoucherEntryAiAdvice.Read(Capital, new("""{"accounts":[{"code":"1002"}]}""", 0), confirmed));
    }

    [TestMethod]
    public void RedactionConcealsContactAndAccountNumbers()
    {
        var result = VoucherEntryAiAdvice.Redact("来款1000元，邮件 test@example.com，账户 1234 5678 9123 4567");
        Assert.Contains("1000元", result);
        Assert.IsFalse(result.Contains("example.com") || result.Contains("9123"));
    }
}
