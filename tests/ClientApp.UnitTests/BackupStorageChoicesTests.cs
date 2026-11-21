using eShop.ClientApp.Services.Shops;
using eShop.Shop.Backups;

namespace ClientApp.UnitTests;

[TestClass]
public sealed class BackupStorageChoicesTests
{
    [TestMethod]
    public void SamePcFixtureAndDisconnectedTargetsAreNotChoices()
    {
        var options=BackupStorageChoices.Options([
            new(BackupStorageChoices.LegacyTestDirectoryId,"本机外部目录验收（非异机）",true,null),
            new("usb:offline","未连接U盘",false,null)]);
        Assert.HasCount(1,options);
        Assert.AreEqual("",options[0].Id);
        Assert.AreEqual("仅保存在本机",options[0].Name);
    }

    [TestMethod]
    public void ConnectedStorageKeepsItsActualNameAndIdentity()
    {
        BackupDestination[] connected=[new("usb:one","店铺备份U盘",true,100),
            new("approved:办公室NAS","办公室NAS",true,null),new("cloud:own","店主已有云存储",true,null)];
        var options=BackupStorageChoices.Options(connected);
        Assert.HasCount(4,options);
        CollectionAssert.AreEqual(connected,options.Skip(1).ToArray());
        Assert.IsFalse(options.Any(item=>item.Id==BackupStorageChoices.LegacyTestDirectoryId));
    }
}
