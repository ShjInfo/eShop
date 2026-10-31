using System.Net;
using eShop.ClientApp.Exceptions;
using eShop.ClientApp.Services.Feedback;
using eShop.ClientApp.Services.RequestProvider;

namespace ClientApp.UnitTests.Services;

[TestClass]
public class UserFeedbackServiceTests
{
    [TestMethod]
    public void PublishExceptionUsesBackendJsonMessageAndWarningLevel()
    {
        var service = new UserFeedbackService();

        var feedback = service.PublishException(
            new HttpRequestExceptionEx(HttpStatusCode.Conflict, "{\"message\":\"用户名审核未通过\"}"),
            "用户名更新失败",
            "请稍后重试");

        Assert.AreEqual(FeedbackLevel.Warning, feedback.Level);
        Assert.AreEqual("用户名审核未通过", feedback.Message);
        Assert.HasCount(1, service.Messages);
    }

    [TestMethod]
    public void PublishExceptionPreservesUsernameReviewMessage()
    {
        var service = new UserFeedbackService();

        var feedback = service.PublishException(
            new HttpRequestExceptionEx(HttpStatusCode.UnprocessableEntity, "{\"message\":\"用户名审核未通过：包含不允许的词语‘客服’。\"}"),
            "用户名更新失败",
            "请稍后重试");

        Assert.AreEqual(FeedbackLevel.Warning, feedback.Level);
        Assert.AreEqual("用户名审核未通过：包含不允许的词语‘客服’。", feedback.Message);
    }

    [TestMethod]
    public void PublishExceptionFallsBackWhenBackendMessageIsEmpty()
    {
        var service = new UserFeedbackService();

        var feedback = service.PublishException(
            new Exception(),
            "操作失败",
            "请稍后重试");

        Assert.AreEqual(FeedbackLevel.Error, feedback.Level);
        Assert.AreEqual("请稍后重试", feedback.Message);
    }

    [TestMethod]
    public void PublishExceptionReadsAuthenticationBackendMessage()
    {
        var service = new UserFeedbackService();

        var feedback = service.PublishException(
            new ServiceAuthenticationException("{\"message\":\"登录状态已失效，请重新登录。\"}"),
            "用户名更新失败",
            "请稍后重试");

        Assert.AreEqual(FeedbackLevel.Warning, feedback.Level);
        Assert.AreEqual("登录状态已失效，请重新登录。", feedback.Message);
    }
}
