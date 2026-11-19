using System.Reflection;
using ClientApp.UnitTests.Mocks;
using eShop.ClientApp.Services.Shops;
using eShop.ClientApp.Models.Catalog;

namespace ClientApp.UnitTests.ViewModels;

[TestClass]
public class ShopPromotionsViewModelTests
{
    [TestMethod]
    [DataRow(0, "8", true, 20)]
    [DataRow(1, "15", false, 15)]
    [DataRow(2, "", true, 100)]
    public async Task SaveWritesRealPricingConfigurationAndPreservesLatestProduct(int mode, string input, bool percentage, int amount)
    {
        var (vm, backend) = Create();
        await vm.InitializeAsync(); vm.EditCommand.Execute(vm.Products.Single());
        vm.HasOffer = true; vm.OfferMode = mode; vm.Discount = input;
        vm.StartDate = DateTime.Today; vm.StartTime = TimeSpan.Zero;
        vm.EndDate = DateTime.Today.AddDays(1); vm.EndTime = TimeSpan.Zero;
        vm.Tiers.Add(new() { MinimumQuantity = "3", UnitPrice = "80" });
        vm.TrialMode = 1; vm.TrialTerms = "试用1天，到店体验。";
        vm.HasLottery = true; vm.LotteryTerms = "每单1次，下周开奖。";
        // A separate editor changed description after this page opened.
        backend.Latest.Description = "刚修改的说明";
        await vm.SaveCommand.ExecuteAsync(null);
        var saved = backend.Saved!;
        Assert.IsNotNull(saved);
        Assert.AreEqual("刚修改的说明", saved.Description);
        Assert.AreEqual(100m, saved.Price);
        Assert.AreEqual(percentage, saved.Variants.Offer.IsPercentage);
        Assert.AreEqual((decimal)amount, saved.Variants.Offer.Discount);
        Assert.AreEqual(TimeSpan.Zero, saved.Variants.Offer.StartsAt.Offset);
        Assert.AreEqual(3, saved.Variants.QuantityPrices.Single().MinimumQuantity);
        Assert.AreEqual(80m, saved.Variants.QuantityPrices.Single().UnitPrice);
        Assert.AreEqual(backend.Choice, saved.Variants.Values.Single());
        Assert.AreEqual(false, saved.Variants.AllowsComments);
        var card = new CatalogItem { Price = saved.Price, Variants = saved.Variants };
        Assert.AreEqual(percentage ? 100 - amount : 85, card.DisplayPrice);
        Assert.IsTrue(card.BenefitTags.Any(tag => tag.Label == "尝" && tag.Description.Contains("试用1天")));
        Assert.IsTrue(card.BenefitTags.Any(tag => tag.Label == "奖" && tag.Description.Contains("下周开奖")));
    }

    [TestMethod]
    public async Task FutureOfferIsPreviewThenCanBeDisabledWithoutChangingBasePrice()
    {
        var (vm, backend) = Create();
        await vm.InitializeAsync(); vm.EditCommand.Execute(vm.Products.Single());
        vm.HasOffer = true; vm.Discount = "8";
        vm.StartDate = DateTime.Today.AddDays(1); vm.StartTime = TimeSpan.Zero;
        vm.EndDate = DateTime.Today.AddDays(2); vm.EndTime = TimeSpan.Zero;
        await vm.SaveCommand.ExecuteAsync(null);
        var card = new CatalogItem { Price = backend.Saved!.Price, Variants = backend.Saved.Variants };
        Assert.AreEqual(100m, card.DisplayPrice);
        Assert.IsTrue(card.BenefitTags.Any(tag => tag.Label == "预告"));
        vm.HasOffer = false;
        await vm.SaveCommand.ExecuteAsync(null);
        Assert.IsNull(backend.Saved!.Variants.Offer);
        Assert.AreEqual(100m, backend.Saved.Price);
    }

    [TestMethod]
    [DataRow("terms")]
    [DataRow("dates")]
    [DataRow("duplicate-tier")]
    [DataRow("discount")]
    public async Task InvalidActivityCannotWritePrices(string invalid)
    {
        var (vm, backend) = Create();
        await vm.InitializeAsync(); vm.EditCommand.Execute(vm.Products.Single());
        if (invalid == "terms") vm.HasLottery = true;
        if (invalid == "dates") { vm.HasOffer = true; vm.Discount = "8"; vm.EndDate = vm.StartDate; vm.EndTime = vm.StartTime; }
        if (invalid == "duplicate-tier") { vm.Tiers.Add(new() { MinimumQuantity = "3", UnitPrice = "80" }); vm.Tiers.Add(new() { MinimumQuantity = "3", UnitPrice = "70" }); }
        if (invalid == "discount") { vm.HasOffer = true; vm.Discount = "10"; }
        await vm.SaveCommand.ExecuteAsync(null);
        Assert.IsNull(backend.Saved);
        Assert.IsFalse(string.IsNullOrWhiteSpace(vm.Message));
    }

    [TestMethod]
    public async Task NonOwnerCannotLoadOrSaveActivities()
    {
        var (vm, backend) = Create(false);
        await vm.InitializeAsync();
        Assert.IsFalse(vm.CanManage); Assert.IsEmpty(vm.Products);
        await vm.SaveCommand.ExecuteAsync(null);
        Assert.IsNull(backend.Saved);
    }

    [TestMethod]
    public void AllPromotionEntriesHaveRoutesAndRemainShopScoped()
    {
        var vm = new AdminNavigationViewModel(); vm.ConfigureAccess(false, true);
        foreach (var key in new[] { "shop-promotion-bundles", "shop-full-reductions", "shop-limited-discounts", "shop-direct-discounts", "shop-free-offers", "shop-offer-previews", "shop-trials", "shop-lotteries" })
        {
            var item = vm.Select(key);
            vm.SetCurrentSection(key);
            Assert.IsNotNull(item); Assert.IsFalse(string.IsNullOrWhiteSpace(item.Route));
            Assert.AreEqual("促销活动", item.Group); Assert.IsTrue(vm.ShowShopSection);
        }
        vm.ConfigureAccess(false, false);
        Assert.IsFalse(vm.VisibleItems.Any(item => item.Group == "促销活动"));
    }

    private static (ShopPromotionsViewModel, ServiceDouble) Create(bool owner = true)
    {
        var service = DispatchProxy.Create<IShopWorkspaceService, ServiceDouble>();
        var backend = (ServiceDouble)(object)service; backend.Owner = owner;
        var vm = new ShopPromotionsViewModel(service, new MockNavigationService());
        vm.ApplyQueryAttributes(new Dictionary<string, object> { ["shopId"] = 73129 });
        return (vm, backend);
    }
    public class ServiceDouble : DispatchProxy
    {
        public bool Owner = true;
        public ShopVariantValue Choice = new(Guid.NewGuid(), "颜色", "红", 5);
        public ShopProduct Latest = new() { Id = 1, Price = 100, Name = "商品", Description = "原说明" };
        public ShopProduct? Saved;
        protected override object? Invoke(MethodInfo? method, object?[]? args)
        {
            args ??= [];
            switch (method!.Name)
            {
                case nameof(IShopWorkspaceService.GetStoreDirectoryAsync): return Task.FromResult(new List<ShopDirectoryEntry> { new(73129, "活动测试店", "", "", Owner) });
                case nameof(IShopWorkspaceService.GetStoreProductsAsync):
                    Latest.Variants ??= new([Choice], [], AllowsComments: false, AllowsRatings: true);
                    return Task.FromResult(new ShopProductPage(0, 20, 1, [Latest]));
                case nameof(IShopWorkspaceService.SaveStoreProductAsync): Saved = (ShopProduct)args[1]!; return Task.FromResult(Saved);
                default: throw new NotSupportedException(method.Name);
            }
        }
    }
}
