using System.Net;
using System.Text.RegularExpressions;
using eShop.WebApp.Services.Commerce;

namespace eShop.WebApp.UnitTests;

public sealed partial class PrivateMessageTests
{
    [TestMethod]
    public async Task FormalLetterContactIdentityIsImmutableAndGenericDraftDoesNotRestoreIt()
    {
        await using var host=await WorkspaceTestHost.StartAsync();using var browser=host.Browser();await Login(browser);
        var contact=CommerceBackend.TestContactId;
        var html=await Html(browser,$"/messages/compose?contact={contact}");
        Assert.Contains("不使用私聊的端到端加密",WebUtility.HtmlDecode(html));Assert.DoesNotContain("id=\"recipient-name\"",html);
        var fields=Form(html,"/messages/prepare");fields["Recipient"]="mallory";fields["Title"]="正式通知";fields["Text"]="按原联系人投递";
        using var prepared=await Upload(browser,fields);var review=await Follow(browser,prepared);
        Assert.DoesNotContain("mallory",review);Assert.Contains("已同意的联系人",WebUtility.HtmlDecode(review));
        using var sent=await Post(browser,"/messages/send",Form(review,"/messages/send"));await Follow(browser,sent);
        var request=host.Backend.Commerce.MessageSends.Single().Request;
        Assert.AreEqual(contact,request.ContactId);Assert.AreEqual("alice",request.ExpectedSenderSubject);Assert.AreEqual("",request.RecipientUserName);
        using var duplicate=await Post(browser,"/messages/send",Form(review,"/messages/send"));await Follow(browser,duplicate);Assert.HasCount(1,host.Backend.Commerce.MessageSends);
        var generic=await Html(browser,"/messages/compose");Assert.Contains("id=\"recipient-name\"",generic);Assert.DoesNotContain("按原联系人投递",WebUtility.HtmlDecode(generic));
    }

    [TestMethod]
    public async Task FormalLetterRemovesOneSavedFileAtomicallyAndRejectsStaleAccountOrReadyRequests()
    {
        await using var host=await WorkspaceTestHost.StartAsync();using var browser=host.Browser();await Login(browser);
        using var saved=await SaveDraft(browser,await Draft(browser),new WebMessageFile("甲.txt",[1]),new WebMessageFile("乙.txt",[2]));
        var html=await Follow(browser,saved);var fields=Form(html,"/messages/prepare");fields["RemoveAttachment"]="0";fields["Text"]="移除时尚未保存的文字";
        using var removed=await Post(browser,"/messages/remove-attachment",fields);var updated=await Follow(browser,removed);
        Assert.Contains("移除时尚未保存的文字",WebUtility.HtmlDecode(updated));Assert.DoesNotContain("甲.txt",WebUtility.HtmlDecode(updated));Assert.Contains("乙.txt",WebUtility.HtmlDecode(updated));
        using var stale=await Post(browser,"/messages/remove-attachment",fields);Assert.AreEqual(HttpStatusCode.Conflict,stale.StatusCode);
        var current=Form(updated,"/messages/prepare");current["RemoveAttachment"]="99";
        using var invalid=await Post(browser,"/messages/remove-attachment",current);Assert.AreEqual(HttpStatusCode.BadRequest,invalid.StatusCode);
        current["RemoveAttachment"]="0";current["Recipient"]="bob";current["Title"]="正式通知";current["Text"]="移除时尚未保存的文字";
        using var review=await Upload(browser,current);var ready=await Follow(browser,review);
        var frozen=Form(ready,"/messages/send");frozen["RemoveAttachment"]="0";
        using var blocked=await Post(browser,"/messages/remove-attachment",frozen);Assert.AreEqual(HttpStatusCode.BadRequest,blocked.StatusCode);
        await Login(browser,"bob");var own=await Draft(browser);frozen["__RequestVerificationToken"]=own["__RequestVerificationToken"];
        using var cross=await Post(browser,"/messages/remove-attachment",frozen);Assert.AreEqual(HttpStatusCode.Conflict,cross.StatusCode);
        Assert.IsEmpty(host.Backend.Commerce.MessageSends);
    }

    [TestMethod]
    public async Task FormalLetterPickerAndConversationEntryExposeStorageRulesWithoutChatFallback()
    {
        await using var host=await WorkspaceTestHost.StartAsync();using var browser=host.Browser();await Login(browser);
        var picker=WebUtility.HtmlDecode(await Html(browser,"/messages/compose?choose=true"));
        Assert.Contains("选择收件人",picker);Assert.Contains("support",picker);Assert.DoesNotContain("data-message-compose",picker);
        var conversation=WebUtility.HtmlDecode(await Html(browser,$"/messages/contacts/{CommerceBackend.TestContactId}/private"));
        Assert.Contains("写成正式信件",conversation);Assert.DoesNotContain("未核对→平台存管",conversation);
        var home=await Html(browser,"/messages/chats");Assert.DoesNotContain("data-chat-list-items",home);
        var history=WebUtility.HtmlDecode(await Html(browser,"/messages/chats?history=true"));Assert.Contains("历史店铺咨询",history);Assert.Contains("data-chat-list-items",history);
        var html=await Html(browser,"/messages/compose");
        var output=Path.Combine(AppContext.BaseDirectory,"formal-letter-ui");Directory.CreateDirectory(output);
        await File.WriteAllTextAsync(Path.Combine(output,"compose.html"),html,TestContext.CancellationToken);
        Assert.Contains("data-draft-save-status",html);Assert.Contains("data-letter-recipient-chips",html);
        using var guest=host.Browser();using var denied=await guest.GetAsync("/messages/compose");Assert.AreEqual(HttpStatusCode.Redirect,denied.StatusCode);
    }
}
