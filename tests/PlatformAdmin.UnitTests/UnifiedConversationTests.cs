using eShop.PlatformAdmin.API;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace PlatformAdmin.UnitTests;

public sealed partial class ShopApplicationTests
{
    [TestMethod]
    public async Task ConversationLettersRequireConsentMatchActualAccountsAndKeepUnread()
    {
        var ct = CancellationToken.None;
        var first = await OwnerAsync(); var second = await OwnerAsync(); var outsider = await OwnerAsync();
        var a = first.ToString("D"); var b = second.ToString("D"); var c = outsider.ToString("D");
        var contact = await Repository.ShareContactAsync(a, first, "同名", b, "同名", ct);
        var letter = new SendPlatformMessage(Guid.NewGuid(), "B", "历史正文", "仅本人可见");
        await Repository.SendMessageAsync(letter, a, b, "同名", ct);
        await Repository.SendMessageAsync(new(Guid.NewGuid(), "B", "同名第三人", "不能混入"), c, b, "同名", ct);
        Assert.IsNull((await Repository.GetMessageThreadAsync(letter.Id, b, second, ct)).Single().ContactId);
        await Assert.ThrowsExactlyAsync<ShopRegistrationException>(() => Repository.GetContactLettersAsync(contact.Id, b, second, ct));
        await Repository.DecideContactAsync(new(contact.Id, true), b, second, ct);
        var rows = await Repository.GetContactLettersAsync(contact.Id, b, second, ct);
        Assert.HasCount(1, rows);
        Assert.AreEqual(letter.Id, rows.Single().Id);
        Assert.AreEqual(contact.Id, rows.Single().ContactId);
        Assert.IsFalse(rows.Single().IsRead);
        Assert.AreEqual(contact.Id, (await Repository.GetMessageThreadAsync(letter.Id, a, first, ct)).Single().ContactId);
        await Assert.ThrowsExactlyAsync<ShopRegistrationException>(() => Repository.GetContactLettersAsync(contact.Id, c, outsider, ct));
        await Assert.ThrowsExactlyAsync<ShopRegistrationException>(() => Repository.GetContactLettersAsync(contact.Id, b, outsider, ct));
    }
}
