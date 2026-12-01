using eShop.ClientApp.Services.Shops;
using eShop.Shop.API;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace ClientApp.UnitTests.Services;

[TestClass]
public sealed class VoucherEntrySeedTests
{
    [TestMethod]
    public void CopySeedKeepsEditableFieldsWithExactAmounts()
    {
        var key = Guid.NewGuid();
        var original = new ShopVoucherHeader(1, key, "VC2026120001", "2026-12-01", 1, "Sale", Guid.NewGuid(), 1,
            12.3456m, 12.3456m, false, null, DateTime.UtcNow, Guid.NewGuid(), new string('注', 499));
        var voucher = new ShopVoucherDetail(original,
            [new(1, 10, "1001", 12.3456m, 0, "CNY", 1, 2, 3, 4, "aux:1", "分录摘要", "库存现金")],
            Documents: [new(Guid.NewGuid(), "附件.png", "image/png", 10, DateTime.UtcNow)]);

        var seed = VoucherEntrySeed.FromDetail(voucher);
        CollectionAssert.AreEqual(new[] { new ShopVoucherLineInput("1001", 12.3456m, 0, 1, 2, 3, 4, "aux:1", "分录摘要") }, seed.Lines);
        Assert.StartsWith("复制自 VC2026120001 · 注", seed.Memo);
        Assert.AreEqual(500, seed.Memo.Length);
        Assert.AreEqual("复制自 手工草稿", VoucherEntrySeed.FromDetail(voucher with { Header = original with { VoucherNumber = null, Memo = null } }).Memo);
    }

    [TestMethod]
    public void CopyPreflightRejectsUnsaveableAmountsAndUnavailableAccounts()
    {
        var seed = new VoucherEntrySeed("复制样本", [new("1002", 1.0001m, 0)]);
        Assert.Contains("第 1 条分录", seed.AmountBlockReason());
        seed = seed with { Lines = [new("1002", 1.1200m, 0)] };
        Assert.IsNull(seed.AmountBlockReason());
        Assert.Contains("1002 不存在", seed.AccountBlockReason([]));
        var account = new ShopAccountingAccount(2, "1002", "银行存款", 1, 1, null, 1, true, false, null);
        Assert.Contains("已停用", seed.AccountBlockReason([account]));
        Assert.Contains("末级科目", seed.AccountBlockReason([account with { IsActive = true, IsLeaf = false }]));
        Assert.IsNull(seed.AccountBlockReason([account with { IsActive = true }]));
    }
}
