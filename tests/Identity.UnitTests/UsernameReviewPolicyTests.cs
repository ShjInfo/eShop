using eShop.Identity.API.Services;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Identity.UnitTests;

[TestClass]
public sealed class UsernameReviewPolicyTests
{
    [TestMethod]
    public void ForbiddenUsernameReturnsExplicitReviewMessage()
    {
        var result = UsernameReviewPolicy.Review("客服小助手");

        Assert.IsFalse(result.Approved);
        Assert.AreEqual("用户名审核未通过：包含不允许的词语“客服”。", result.Message);
    }

    [TestMethod]
    public void ValidUsernamePassesReview()
    {
        var result = UsernameReviewPolicy.Review("alice_2026");

        Assert.IsTrue(result.Approved);
        Assert.AreEqual("用户名审核通过。", result.Message);
    }
}
