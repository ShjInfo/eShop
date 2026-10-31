using ClientApp.UnitTests.Mocks;
using eShop.ClientApp.ViewModels;

namespace ClientApp.UnitTests.ViewModels;

[TestClass]
public class MapViewModelTests
{
    [TestMethod]
    public void UsesDefaultStoreLocationWhenThereAreNoBranches()
    {
        var viewModel = new MapViewModel(new MockNavigationService());
        var defaultLocation = new Location(30.0, 120.0);

        viewModel.DefaultStoreLocation = defaultLocation;

        Assert.AreSame(defaultLocation, viewModel.MapCenter);
    }

    [TestMethod]
    public void UsesFirstBranchInsteadOfDefaultStoreLocation()
    {
        var viewModel = new MapViewModel(new MockNavigationService())
        {
            DefaultStoreLocation = new Location(30.0, 120.0)
        };
        var branchLocation = new Location(31.0, 121.0);

        viewModel.Stores =
        [
            new Store
            {
                Description = "分店",
                Location = branchLocation
            }
        ];

        Assert.AreSame(branchLocation, viewModel.MapCenter);
    }
}
