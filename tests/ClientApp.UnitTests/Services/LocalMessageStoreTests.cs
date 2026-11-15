using eShop.ClientApp.Models.Shops;
using eShop.ClientApp.Services.Shops;

namespace ClientApp.UnitTests.Services;

[TestClass]
public sealed class LocalMessageStoreTests
{
    [TestMethod]
    public async Task MailAndAttachmentsPersistPerUsernameAndStableAccountAcrossRestartAndRename()
    {
        var root=Path.Combine(Path.GetTempPath(),"eshop-local-mail-tests-"+Guid.NewGuid().ToString("N"));
        try
        {
            var store=new LocalMessageStore(root);var id=Guid.NewGuid();
            var draft=new SendPlatformMessage(Guid.NewGuid(),"alice|bob","草稿标题","草稿内容",[new("录音.wav",[1,2,3])]);
            var mailbox=new LocalMailbox{Subject="owner-one",Draft=draft};
            var reviewId=Guid.NewGuid();mailbox.ReviewDrafts[reviewId]=draft with{ApplicationId=reviewId,Subject="审核草稿"};
            mailbox.ReviewDraftSources[reviewId]=["位置问题"];
            mailbox.Inbox.Add(new(Guid.NewGuid(),Guid.NewGuid(),null,"收件标题","正文","alice",false,true,DateTime.UtcNow));
            mailbox.Sent.Add(new(Guid.NewGuid(),"bob","已发标题","内容",DateTime.UtcNow,[new(id,"照片.png",3)]));
            await store.SaveAsync("owner-one","test-a",mailbox);
            await store.SaveFileAsync("owner-one","test-a",id,new("照片.png",[1,2,3]));
            var restarted=new LocalMessageStore(root);var restored=await restarted.LoadAsync("owner-one","test-a");
            Assert.AreEqual(draft.Id,restored.Draft.Id);Assert.HasCount(1,restored.Inbox);Assert.HasCount(1,restored.Sent);
            Assert.AreEqual(reviewId,restored.ReviewDrafts[reviewId].ApplicationId);Assert.AreEqual("审核草稿",restored.ReviewDrafts[reviewId].Subject);
            CollectionAssert.AreEqual(new[]{"位置问题"},restored.ReviewDraftSources[reviewId]);
            Assert.HasCount(1,restored.Draft.Attachments!);
            Assert.IsNull((await restarted.LoadAsync("owner-two","test-a")).Draft);
            Assert.IsNull(await restarted.LoadFileAsync("owner-two","test-a",new(id,"照片.png",3)));
            var renamed=await restarted.LoadAsync("owner-one","new-name");Assert.AreEqual(draft.Id,renamed.Draft.Id);
            var file=await restarted.LoadFileAsync("owner-one","new-name",new(id,"照片.png",3));Assert.IsNotNull(file);CollectionAssert.AreEqual(new byte[]{1,2,3},file.Content);
            await restarted.RemoveFileAsync("owner-one","new-name",id);
            Assert.IsNull(await restarted.LoadFileAsync("owner-one","new-name",new(id,"照片.png",3)));
        }
        finally
        {
            if(Path.GetFullPath(root).StartsWith(Path.GetFullPath(Path.GetTempPath()),StringComparison.OrdinalIgnoreCase)&&Directory.Exists(root))Directory.Delete(root,true);
        }
    }
}
