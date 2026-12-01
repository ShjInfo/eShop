using eShop.Shop.API;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace ClientApp.UnitTests;

[TestClass]
public class OpeningAuxiliaryTests
{
    [TestMethod]
    public void SuggestedCodesAreUniqueAndSettledHistoryDoesNotPost()
    {
        Assert.AreEqual(ShopOpeningAuxiliaries.All.Count,ShopOpeningAuxiliaries.All.Select(x=>x.Code).Distinct().Count());
        foreach(var item in ShopOpeningAuxiliaries.All)
        {
            Assert.IsTrue(item.Code.Length>0&&item.Name.Length>0&&item.Category.Length>0);
            Assert.AreEqual(item,ShopOpeningAuxiliaries.Find(item.Code));
            Assert.AreEqual(item.Kind=="SettledExpense",item.AccountCode.Length==0);
        }
        Assert.IsNull(ShopOpeningAuxiliaries.Find("unknown"));
    }

    [TestMethod]
    public void PartyCompletionTrimsDeduplicatesFiltersAndBoundsSuggestions()
    {
        CollectionAssert.AreEqual(new[]{"Alice","ALICIA"},ShopOpeningAuxiliaries.MatchParties([" Alice ","alice","ALICIA"," ","Bob"],"ali"));
        Assert.HasCount(8,ShopOpeningAuxiliaries.MatchParties(Enumerable.Range(0,30).Select(i=>"供应商"+i),"供应"));
        Assert.IsEmpty(ShopOpeningAuxiliaries.MatchParties(["甲方"],"乙"));
    }
}
