using System.Net;

namespace eShop.WebApp.UnitTests;

public sealed partial class PrivateMessageTests
{
    [TestMethod]
    public async Task ContactIdentityAndTextSurviveRestartAndStayAccountIsolated()
    {
        using var folder=new DurableTestFolder();Guid id;
        await using(var first=await WorkspaceTestHost.StartAsync(draftRoot:folder.Root))
        {
            using var browser=first.Browser();await Login(browser);
            var html=await Html(browser,"/messages/contact/community/77777777-7777-7777-7777-777777777777");id=DraftId(html);
            var fields=Form(html,"/messages/prepare");fields["Title"]="保存的服务咨询";fields["Text"]="重启后继续填写";
            using var saved=await Post(browser,"/messages/save",fields);Assert.AreEqual(HttpStatusCode.Redirect,saved.StatusCode);
        }
        await using var restarted=await WorkspaceTestHost.StartAsync(draftRoot:folder.Root);using var current=restarted.Browser();await Login(current);
        var restored=await Html(current,"/messages/contact/community/77777777-7777-7777-7777-777777777777");Assert.AreEqual(id,DraftId(restored));Assert.Contains("重启后继续填写",WebUtility.HtmlDecode(restored));Assert.DoesNotContain("id=\"recipient-name\"",restored);
        await Login(current,"bob");var own=await Html(current,"/messages/contact/community/77777777-7777-7777-7777-777777777777");Assert.AreNotEqual(id,DraftId(own));Assert.DoesNotContain("重启后继续填写",WebUtility.HtmlDecode(own));
    }
    [TestMethod]
    public async Task CaptainContactDraftKeepsRecipientRestoresWithoutOverwritingAndSendsOnlyOnConfirmation()
    {
        await using var host=await WorkspaceTestHost.StartAsync();using var browser=host.Browser();await Login(browser);
        var html=await Html(browser,"/messages/contact/community/77777777-7777-7777-7777-777777777777");Assert.Contains("公开小区 · 小区团长",WebUtility.HtmlDecode(html));Assert.DoesNotContain("id=\"recipient-name\"",html);
        Assert.HasCount(0,host.Backend.Commerce.MessageSends);
        var fields=Form(html,"/messages/prepare");fields["Recipient"]="malicious-other";fields["Title"]="营业咨询";fields["Text"]="请问能安排送货吗？";
        using var saved=await Post(browser,"/messages/save",fields);Assert.AreEqual(HttpStatusCode.Redirect,saved.StatusCode);
        var resumed=await Html(browser,"/messages/contact/community/77777777-7777-7777-7777-777777777777");Assert.Contains("请问能安排送货吗？",WebUtility.HtmlDecode(resumed));Assert.DoesNotContain("malicious-other",resumed);
        var prepare=Form(resumed,"/messages/prepare");prepare["Title"]="营业咨询";prepare["Text"]="请问能安排送货吗？";
        using var prepared=await Post(browser,"/messages/prepare",prepare);Assert.AreEqual(HttpStatusCode.Redirect,prepared.StatusCode);
        var review=await Html(browser,prepared.Headers.Location!.OriginalString);
        using var sent=await Post(browser,"/messages/send",Form(review,"/messages/send"));Assert.AreEqual(HttpStatusCode.Redirect,sent.StatusCode);
        var request=host.Backend.Commerce.MessageSends.Single().Request;
        Assert.IsNull(request.ShopId);Assert.AreEqual(Guid.Parse("77777777-7777-7777-7777-777777777777"),request.DistrictId);Assert.AreEqual("alice",request.ExpectedSenderSubject);Assert.AreEqual("",request.RecipientUserName);
        Assert.AreEqual(host.Backend.Commerce.CardContact.PersonId,request.ExpectedRecipientPerson);
        using var guest=host.Browser();using var auth=await guest.GetAsync("/messages/contact/community/77777777-7777-7777-7777-777777777777");Assert.AreEqual(HttpStatusCode.Redirect,auth.StatusCode);
    }
    [TestMethod]
    public async Task CaptainCardCreatesBoundDistrictDraftAndReassignmentPreventsPreparation()
    {
        await using var host=await WorkspaceTestHost.StartAsync();using var browser=host.Browser();await Login(browser);
        var html=await Html(browser,"/messages/contact/community/77777777-7777-7777-7777-777777777777");
        Assert.Contains("公开小区 · 小区团长",WebUtility.HtmlDecode(html));
        host.Backend.Commerce.CardContact=host.Backend.Commerce.CardContact with{PersonId=Guid.NewGuid()};
        var form=Form(html,"/messages/prepare");form["Title"]="小区咨询";form["Text"]="服务时间咨询";
        using var response=await Post(browser,"/messages/prepare",form);Assert.AreEqual(HttpStatusCode.Redirect,response.StatusCode);
        var review=await Html(browser,response.Headers.Location!.OriginalString);Assert.Contains("团长已变更",WebUtility.HtmlDecode(review));Assert.HasCount(0,host.Backend.Commerce.MessageSends);
    }
}
