using Dapper;
using eShop.PlatformAdmin.API;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Npgsql;

namespace PlatformAdmin.UnitTests;

public sealed partial class ShopApplicationTests
{
    [TestMethod]
    public async Task StatusChangeQueuesDurableRuntimeSwitchAndDeliveryPreservesRevision()
    {
        var repository = Repository;
        var completedFixture=0;
        await WithCommerceAsync(async(_,_,shop,_)=>
        {
            completedFixture=shop;
            await repository.SetShopStatusAsync(shop,new(true,"测试完成后清理",0),Guid.NewGuid(),CancellationToken.None);
            await using var pending=new NpgsqlConnection(ConnectionString);
            Assert.AreEqual(1,await pending.ExecuteScalarAsync<int>("SELECT COUNT(*) FROM dbo.ShopRuntimeStateOutbox WHERE ShopId=@shop",new{shop}));
        });
        await using(var cleaned=new NpgsqlConnection(ConnectionString))
            Assert.AreEqual(0,await cleaned.ExecuteScalarAsync<int>("SELECT COUNT(*) FROM dbo.ShopRuntimeStateOutbox WHERE ShopId=@completedFixture",new{completedFixture}));
        var owner = await OwnerAsync();
        var application = await repository.SubmitApplicationAsync(Guid.NewGuid().ToString(), Submit(), CancellationToken.None);
        var approved = await repository.ReviewApplicationAsync(application.Id, Guid.NewGuid(), new(Shop(owner), "通过"), true, CancellationToken.None);
        var id = approved.ShopId!.Value;
        await using var connection = new NpgsqlConnection(ConnectionString);
        await connection.ExecuteAsync("""
            CREATE TABLE dbo.ShopInstance(Id int PRIMARY KEY,GlobalShopId int NOT NULL,IsActive boolean NOT NULL);
            INSERT INTO dbo.ShopInstance VALUES(1,@id,true);
            UPDATE dbo.Shop SET DatabaseProvisioningStatus=2,DatabaseName=@database WHERE Id=@id;
            """, new { id, database = Database });
        var stopped = await repository.SetShopStatusAsync(id, new(true, "暂停营业", 0), Guid.NewGuid(), CancellationToken.None);
        Assert.IsTrue(stopped.IsDisabled);
        Assert.AreEqual(1,await connection.ExecuteScalarAsync<int>("SELECT COUNT(*) FROM dbo.ShopRuntimeStateOutbox WHERE ShopId=@id",new{id}));
        await ShopRuntimeStateWorker.SynchronizeAsync(Configuration,CancellationToken.None);
        Assert.IsFalse(await connection.ExecuteScalarAsync<bool>("SELECT IsActive FROM dbo.ShopInstance WHERE Id=1;"));
        await repository.SetShopStatusAsync(id, new(false, null, 1), Guid.NewGuid(), CancellationToken.None);
        await ShopRuntimeStateWorker.SynchronizeAsync(Configuration,CancellationToken.None);
        Assert.IsTrue(await connection.ExecuteScalarAsync<bool>("SELECT IsActive FROM dbo.ShopInstance WHERE Id=1;"));
    }
    [TestMethod]
    public async Task DisablePersistsReasonPreservesFlagsAndRejectsStaleChanges()
    {
        var repository = Repository;
        var owner = await OwnerAsync();
        var application = await repository.SubmitApplicationAsync(Guid.NewGuid().ToString(), Submit(), CancellationToken.None);
        var approved = await repository.ReviewApplicationAsync(application.Id, Guid.NewGuid(), new(Shop(owner), "通过"), true, CancellationToken.None);
        var id = approved.ShopId!.Value;
        await using var connection = new NpgsqlConnection(ConnectionString);
        await connection.ExecuteAsync("UPDATE dbo.Shop SET State=State|1024 WHERE Id=@id;", new { id });
        var invalid = await Assert.ThrowsExactlyAsync<eShop.PlatformAdmin.API.ShopRegistrationException>(() => repository.SetShopStatusAsync(id, new(true, " ", 0), Guid.NewGuid(), CancellationToken.None));
        Assert.AreEqual(400, invalid.StatusCode);
        var actor = Guid.NewGuid();
        var stopped = await repository.SetShopStatusAsync(id, new(true, " 暂停经营 ", 0), actor, CancellationToken.None);
        Assert.IsTrue(stopped.IsDisabled);
        Assert.AreEqual("暂停经营", stopped.DisabledReason);
        Assert.AreEqual(1025, stopped.State);
        Assert.AreEqual(1L, stopped.StatusRevision);
        Assert.IsTrue((await repository.GetDisabledShopKeysAsync(CancellationToken.None)).Contains((await repository.GetShopAsync(id, CancellationToken.None))!.ShopInstanceKey));
        var retry = await repository.SetShopStatusAsync(id, new(true, "暂停经营", 0), actor, CancellationToken.None);
        Assert.AreEqual(1L, retry.StatusRevision);
        var stale = await Assert.ThrowsExactlyAsync<eShop.PlatformAdmin.API.ShopRegistrationException>(() => repository.SetShopStatusAsync(id, new(false, null, 0), actor, CancellationToken.None));
        Assert.AreEqual(409, stale.StatusCode);
        var enabled = await repository.SetShopStatusAsync(id, new(false, null, 1), actor, CancellationToken.None);
        Assert.IsFalse(enabled.IsDisabled);
        Assert.AreEqual(2L, enabled.StatusRevision);
        Assert.AreEqual("暂停经营", enabled.DisabledReason);
    }

    [TestMethod]
    public async Task ManagementIncludesPendingApplicationsAndMergesRegisteredApplicationByShopId()
    {
        var repository = Repository;
        var application = await repository.SubmitApplicationAsync(Guid.NewGuid().ToString(), Submit() with { CategoryId = 1, Location = "申请地址" }, CancellationToken.None);
        var pending = (await repository.GetManagedShopsAsync(null, CancellationToken.None)).Single(row => row.ApplicationId == application.Id);
        Assert.AreEqual(0, pending.Id);
        Assert.AreEqual((byte)0, pending.ApplicationStatus);
        Assert.AreEqual("测试分类", pending.CategoryName);
        Assert.AreEqual("申请地址", pending.Address);
        Assert.AreEqual(application.ApplicantSubject, pending.ApplicantSubject);
        Assert.DoesNotContain(application.ContactName, pending.OwnerName);
        var owner = await OwnerAsync();
        var approved = await repository.ReviewApplicationAsync(application.Id, Guid.NewGuid(), new(Shop(owner), "通过"), true, CancellationToken.None);
        var rows = await repository.GetManagedShopsAsync(null, CancellationToken.None);
        Assert.HasCount(1, rows.Where(row => row.ApplicationId == application.Id).ToList());
        var merged = rows.Single(row => row.ApplicationId == application.Id);
        Assert.AreEqual(approved.ShopId, merged.Id);
        Assert.AreEqual((byte)1, merged.ApplicationStatus);
        Assert.AreEqual(merged, (await repository.GetManagedShopsAsync(approved.ShopId, CancellationToken.None)).Single());
    }

    [TestMethod]
    public async Task ManagedShopListAndDetailResolveOwnerCategoryAddressAndKeepIncompleteReferences()
    {
        var owner = await OwnerAsync();
        var repository = Repository;
        await using var connection = new NpgsqlConnection(ConnectionString);
        await connection.ExecuteAsync("INSERT INTO dbo.PersonRoles(Person_Id,CustomerRole_Id) SELECT Id,(SELECT Id FROM dbo.CustomerRole WHERE SystemName='ShopAdministrators' LIMIT 1) FROM dbo.Person WHERE PersonGuid=@owner;", new { owner });
        var registered = await repository.RegisterShopAsync(Shop(owner), CancellationToken.None);
        var list = await repository.GetManagedShopsAsync(null, CancellationToken.None);
        var row = list.Single(shop => shop.Id == registered.Id);
        Assert.AreEqual(owner.ToString(), row.OwnerName);
        Assert.AreEqual("测试分类", row.CategoryName);
        Assert.AreEqual("测试城市 测试路1号", row.Address);
        Assert.AreEqual(registered.Name, row.Name);
        var detail = (await repository.GetManagedShopsAsync(registered.Id, CancellationToken.None)).Single();
        Assert.AreEqual(row, detail);
        Assert.AreEqual(1, detail.State & 1);
        await connection.ExecuteAsync("UPDATE dbo.Shop SET AddressId=-1,ShopCategoryId=-1,OwnerId=-1 WHERE Id=@id;", new { id = registered.Id });
        var incomplete = (await repository.GetManagedShopsAsync(registered.Id, CancellationToken.None)).Single();
        Assert.AreEqual("所有人信息缺失", incomplete.OwnerName);
        Assert.AreEqual("分类信息缺失", incomplete.CategoryName);
        Assert.AreEqual("地址未填写", incomplete.Address);
        Assert.IsEmpty(await repository.GetManagedShopsAsync(int.MaxValue, CancellationToken.None));
    }
}
