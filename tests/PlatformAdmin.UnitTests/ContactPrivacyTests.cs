using Dapper;
using eShop.Chat;
using eShop.PlatformAdmin.API;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Npgsql;

namespace PlatformAdmin.UnitTests;

public sealed partial class ShopApplicationTests
{
    [TestMethod]
    public async Task ContactRequiresConsentAndIsPrivateToTheTwoAccounts()
    {
        var ct = CancellationToken.None;
        var first = await OwnerAsync();
        var second = await OwnerAsync();
        var outsider = await OwnerAsync();
        var a = first.ToString("D");
        var b = second.ToString("D");
        var repository = Repository;
        var card = await repository.IssueContactCardAsync(b, second, "Recipient", ct);
        var request = await repository.RequestContactAsync(card.Code, a, first, "Sender", ct);
        Assert.AreEqual("Pending", request.State);
        Assert.AreEqual("Sender", (await repository.ContactsAsync(b, ct)).Single().Name);
        Assert.IsEmpty(await repository.ContactsAsync(outsider.ToString("D"), ct));
        await Assert.ThrowsExactlyAsync<ShopRegistrationException>(() => repository.DecideContactAsync(new(request.Id, true), a, first, ct));
        await Assert.ThrowsExactlyAsync<ShopRegistrationException>(() => repository.WitnessCasesAsync(request.Id, a, first, ct));
        await Assert.ThrowsExactlyAsync<ShopRegistrationException>(() => repository.DecideContactAsync(new(request.Id, true), b, outsider, ct));
        var approved = await repository.DecideContactAsync(new(request.Id, true), b, second, ct);
        Assert.AreEqual("Accepted", approved.State);
        Assert.AreEqual("Accepted", (await repository.ContactsAsync(a, ct)).Single().State);
        Assert.AreEqual("Accepted", (await repository.ContactsAsync(b, ct)).Single().State);
        Assert.IsEmpty(await repository.WitnessCasesAsync(request.Id, a, first, ct));
        await Assert.ThrowsExactlyAsync<ShopRegistrationException>(() => repository.WitnessCasesAsync(request.Id, a, outsider, ct));
    }

    [TestMethod]
    public async Task WitnessPersistsOnlyMatchingFilesAfterTwoDifferentAccountsConsent()
    {
        var ct = CancellationToken.None;
        var first = await OwnerAsync();
        var second = await OwnerAsync();
        var a = first.ToString("D");
        var b = second.ToString("D");
        var repository = Repository;
        var request = await repository.ShareContactAsync(a, first, "Sender", b, "Recipient", ct);
        await repository.DecideContactAsync(new(request.Id, true), b, second, ct);
        WitnessFile[] files = [new("合约.txt", [1, 2, 3]), new("附件.txt", [4])];
        var start = await repository.StartWitnessAsync(request.Id, new(WitnessDocument.Digest(files)), a, first, ct);
        Assert.AreEqual("Pending", start.State);
        await Assert.ThrowsExactlyAsync<ShopRegistrationException>(() => repository.WitnessReceiptAsync(request.Id, start.Id, b, second, ct));
        await Assert.ThrowsExactlyAsync<ShopRegistrationException>(() => repository.DecideWitnessAsync(request.Id, new(start.Id, "confirm", files), a, first, ct));
        await Assert.ThrowsExactlyAsync<ShopRegistrationException>(() => repository.DecideWitnessAsync(request.Id, new(start.Id, "confirm", files.Reverse().ToArray()), b, second, ct));
        await using var db = new NpgsqlConnection(ConnectionString);
        Assert.AreEqual(0, await db.ExecuteScalarAsync<int>(
            "SELECT count(*)::int FROM dbo.PlatformContractWitnessFile WHERE WitnessId=@Id", new {start.Id}));
        var confirmed = await repository.DecideWitnessAsync(request.Id, new(start.Id, "confirm", files), b, second, ct);
        Assert.AreEqual("Witnessed", confirmed.State);
        var receipt = await repository.WitnessReceiptAsync(request.Id, start.Id, a, first, ct);
        Assert.AreEqual(start.Digest, WitnessDocument.Digest(receipt.Files));
        Assert.AreEqual(confirmed.CompletedOnUtc, receipt.Case.CompletedOnUtc);
        await Assert.ThrowsExactlyAsync<ShopRegistrationException>(() => repository.WitnessReceiptAsync(request.Id, start.Id, a, second, ct));
        await Assert.ThrowsExactlyAsync<ShopRegistrationException>(() => repository.DecideWitnessAsync(request.Id, new(start.Id, "withdraw"), a, first, ct));
    }
}
