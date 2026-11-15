using eShop.ClientApp.Services.Help;

namespace ClientApp.UnitTests.Services.Help;

[TestClass]
public sealed class PurchasingHelpTests
{
    private readonly HelpService _service = new();

    [TestMethod]
    [DataRow(HelpKeys.Receiving, HelpKeys.ReceiptFields)]
    [DataRow(HelpKeys.PurchaseReturns, HelpKeys.ReturnFields)]
    [DataRow(HelpKeys.Stocktake, HelpKeys.StocktakeFields)]
    [DataRow(HelpKeys.Transfer, HelpKeys.TransferFields)]
    public void SectionAndFieldHelpFollowStockPermissions(string section, string field)
    {
        var keys = section.Split('/');
        var context = new HelpContext(keys[0], keys[1], HelpRoles.Owner, 8, 0, null, null);
        foreach (var role in new[] { HelpRoles.Owner, HelpRoles.Warehouse })
        {
            var writer = context with { Role = role };
            Assert.AreEqual(section, _service.Resolve(writer).Key);
            Assert.AreEqual(field, _service.Related(_service.Resolve(writer), writer).Single().Key);
        }
        foreach (var role in new[] { HelpRoles.Viewer, HelpRoles.Purchaser, HelpRoles.Accountant })
        {
            var reader = context with { Role = role };
            Assert.IsNull(_service.Find(section, reader));
            Assert.IsNull(_service.Find(field, reader));
            Assert.AreEqual(HelpKeys.ReadOnly, _service.WriteRestriction(reader, false, 8)?.Key);
        }
        Assert.IsNull(_service.Find(section, context with { FeatureVersion = 7 }));
        Assert.AreEqual(HelpKeys.WritePaused, _service.WriteRestriction(context with { WriteMode = 2 }, true, 8)?.Key);
    }

    [TestMethod]
    [DataRow(HelpKeys.OverReceipt)]
    [DataRow(HelpKeys.OverReturn)]
    [DataRow(HelpKeys.StocktakeStale)]
    [DataRow(HelpKeys.InsufficientStock)]
    [DataRow(HelpKeys.WarehouseInactive)]
    [DataRow(HelpKeys.TransferMismatch)]
    public void ConflictCodesPreferSpecificRecoveryForStockWriters(string code)
    {
        var context = new HelpContext("shop-inventory-reports", "stocktake", HelpRoles.Warehouse, 15, 0, null, code);
        var topic = _service.ResolveFailure(context, 409);
        Assert.AreEqual(code, topic.Key);
        Assert.IsFalse(string.IsNullOrWhiteSpace(topic.Blocks.OfType<HelpParagraph>().Single().Text));
        Assert.AreEqual(HelpKeys.Conflict, _service.ResolveFailure(context with { Role = HelpRoles.Viewer }, 409).Key);
    }
}
