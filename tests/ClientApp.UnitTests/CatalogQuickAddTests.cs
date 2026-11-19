using System.Reflection;
using eShop.ClientApp.Models.Basket;
using eShop.ClientApp.Models.Catalog;
using eShop.ClientApp.Services.Basket;
using eShop.ClientApp.Services.Catalog;
using eShop.ClientApp.Services.Shops;
using eShop.StoreCommerce;

namespace ClientApp.UnitTests;

[TestClass]
public class CatalogQuickAddTests
{
    [TestMethod]
    public async Task PlatformQuickAddIncrementsOneWithoutMutatingReadSnapshot()
    {
        var initial = new CustomerBasket { BuyerId = "customer-a" };
        initial.AddItemToBasket(new BasketItem { ProductId = 7, Quantity = 2, UnitPrice = 10, OldUnitPrice = 12 });
        CustomerBasket? saved = null;
        var basket = Fake<IBasketService>((name, args) => name switch
        {
            "GetBasketAsync" => Task.FromResult(initial),
            "UpdateBasketAsync" => Task.FromResult(saved = (CustomerBasket)args[0]!),
            _ => throw new NotSupportedException(name)
        });
        Assert.AreEqual(3, await CatalogQuickAddService.AddAsync(new() { Id = 7, Price = 10 }, basket, null!, () => true));
        Assert.AreEqual(2, initial.ItemCount);
        Assert.AreEqual(3, saved!.Items.Single().Quantity);
        Assert.AreEqual(12, saved.Items.Single().OldUnitPrice);
    }

    [TestMethod]
    public async Task StoreQuickAddKeepsOtherVariantsAndUsesCartRevision()
    {
        StoreCartChange? sent = null;
        var cart = new StoreCart(9, "CNY", [Line(7, 2), Line(7, 5) with { AttributeValueIds = [Guid.NewGuid()] }]);
        var service = Fake<IStoreCommerceService>((name, args) => name switch
        {
            "GetStoreCartAsync" => Task.FromResult(cart),
            "ChangeStoreCartAsync" => Task.FromResult(Capture((StoreCartChange)args[1]!)),
            _ => throw new NotSupportedException(name)
        });
        StoreCart Capture(StoreCartChange change) { sent = change; return cart; }
        await CatalogQuickAddService.AddAsync(new() { ShopId = 21, Id = 7 }, null!, service, () => true);
        Assert.AreEqual(new StoreCartChange(7, 3, 9), sent);
    }

    [TestMethod]
    public async Task BundleAddsWholeSetWithOneAtomicChangeAndPreservesBundlePrice()
    {
        var bundle = new StoreBundleOption(42, "组合", 25, 10, [new(7, "商品甲", 2), new(8, "商品乙", 1)]);
        var cart = new StoreCart(11, "CNY", [Line(0, 2) with { BundleId = 42, Components = bundle.Components }]);
        var writes = 0;
        StoreCartChange? sent = null;
        var service = Fake<IStoreCommerceService>((name, args) => name switch
        {
            "GetStoreCartAsync" => Task.FromResult(cart),
            "GetStoreBundleOptionsAsync" => Task.FromResult(new[] { bundle }),
            "ChangeStoreCartAsync" => Task.FromResult(Capture((StoreCartChange)args[1]!)),
            _ => throw new NotSupportedException(name)
        });
        StoreCart Capture(StoreCartChange change) { writes++; sent = change; return cart; }
        await CatalogQuickAddService.AddAsync(new() { ShopId = 21, Bundle = bundle }, null!, service, () => true);
        Assert.AreEqual(1, writes);
        Assert.AreEqual(42L, sent!.BundleId);
        Assert.AreEqual(3, sent.Quantity);
        Assert.AreEqual(11L, sent.ExpectedRevision);
        Assert.AreEqual(0, sent.ProductId);
    }

    [TestMethod]
    public async Task AccountChangeDuringReadPreventsWriteAndLocalMutation()
    {
        var current = true;
        var initial = new CustomerBasket { BuyerId = "customer-a" };
        var writes = 0;
        var service = Fake<IBasketService>((name, args) =>
        {
            if (name == "GetBasketAsync") { current = false; return Task.FromResult(initial); }
            writes++; return Task.FromResult((CustomerBasket)args[0]!);
        });
        await Assert.ThrowsAsync<OperationCanceledException>(() => CatalogQuickAddService.AddAsync(new() { Id = 7 }, service, null!, () => current));
        Assert.AreEqual(0, writes);
        Assert.AreEqual(0, initial.ItemCount);
    }

    private static StoreCartLine Line(int id, int quantity) => new(id, Guid.NewGuid(), "商品", 10, quantity, 100, true, false, true);
    private static T Fake<T>(Func<string, object?[], object?> call) where T : class
    {
        var service = DispatchProxy.Create<T, Stub>();
        ((Stub)(object)service).Call = call;
        return service;
    }
    public class Stub : DispatchProxy
    {
        internal Func<string, object?[], object?> Call = null!;
        protected override object? Invoke(MethodInfo? method, object?[]? args) => Call(method!.Name, args ?? []);
    }
}
