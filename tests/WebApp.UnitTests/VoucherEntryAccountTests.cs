using System.Text.Json.Nodes;
using eShop.WebApp.Services.Operations;

namespace WebApp.UnitTests;

[TestClass]
public class VoucherEntryAccountTests
{
    [TestMethod]
    public void KeepsOnlyActiveLeafAccountsInCodeOrder()
    {
        var data = new JsonArray
        {
            new JsonObject { ["accountCode"] = "2202", ["name"] = "应付账款", ["isActive"] = false, ["isLeaf"] = true, ["auxiliary"] = "Supplier" },
            new JsonObject { ["accountCode"] = "6602", ["name"] = "管理费用", ["isActive"] = true, ["isLeaf"] = true, ["auxiliary"] = "Department" },
            new JsonObject { ["accountCode"] = "6001", ["name"] = "主营业务收入", ["isActive"] = true, ["isLeaf"] = false, ["auxiliary"] = "Product" },
            new JsonObject { ["accountCode"] = "1002", ["name"] = "银行存款", ["isActive"] = true, ["isLeaf"] = true, ["auxiliary"] = "FundAccount" }
        };

        var accounts = VoucherEntryAccounts.Read(data);

        CollectionAssert.AreEqual(new[] { "1002", "6602" }, accounts.Select(account => account.Code).ToArray());
        Assert.AreEqual("银行存款", accounts[0].Name);
        Assert.AreEqual("FundAccount", accounts[0].Auxiliary);
    }

    [TestMethod]
    public void HandlesWrappedListsAndEmptyResponses()
    {
        var data = new JsonObject
        {
            ["data"] = new JsonArray
            {
                new JsonObject { ["accountCode"] = "1001", ["name"] = "库存现金", ["isActive"] = true, ["isLeaf"] = true }
            }
        };

        Assert.AreEqual("1001", VoucherEntryAccounts.Read(data).Single().Code);
        Assert.IsEmpty(VoucherEntryAccounts.Read(null));
        Assert.IsEmpty(VoucherEntryAccounts.Read(new JsonObject()));
    }

    [TestMethod]
    public void AuxiliaryNamesAreReadable()
    {
        Assert.AreEqual("商品／客户", VoucherEntryAccounts.AuxiliaryName("Product/Customer"));
        Assert.AreEqual("资金账户", VoucherEntryAccounts.AuxiliaryName("FundAccount"));
        Assert.AreEqual("", VoucherEntryAccounts.AuxiliaryName(null));
    }
}
