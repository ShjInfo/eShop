using System.Globalization;
using ClientApp.UnitTests.Mocks;
using eShop.ClientApp.Converters;
using eShop.ClientApp.Models.User;
using eShop.ClientApp.ViewModels;
using eShop.Community;

namespace ClientApp.UnitTests.ViewModels;

[TestClass]
public sealed class ProfileCommunityRoleTests
{
    [TestMethod]
    public void CustomerListShowsAllRoleCaptionsWhileProfileKeepsSingleCaptainBadge()
    {
        var customer=new eShop.ClientApp.Models.Shops.PlatformCustomerSummary("alice",null,"alice","",true)
            {Roles=["Registered","CommunityCaptains","ShopAdministrators"]};
        Assert.AreEqual("注册客户、小区团长、商家",customer.RolesText);
        CollectionAssert.AreEqual(new[]{"Registered","CommunityCaptains","ShopAdministrators"},customer.Roles);
        Assert.AreEqual("小区团长",new ProfileRoleCaptionConverter().Convert("Registered,CommunityCaptains",typeof(string),null!,CultureInfo.InvariantCulture));
    }
    private static ProfileViewModel Profile()
    {
        var environment=new ApplicationStatusTestEnvironment();var navigation=new MockNavigationService();
        var status=new ShopApplicationStatusViewModel(null!,environment,navigation);
        return new(environment,null!,null!,navigation,null!,null!,status);
    }
    [TestMethod]
    public void LiveAppointmentOverridesRegisteredCaptionAndRevocationRestoresIdentityCaption()
    {
        var vm=Profile();vm.User=new() {UserId="alice",PreferredUsername="alice",Roles=["Registered"]};
        var caption=new ProfileRoleCaptionConverter();
        Assert.AreEqual("注册客户",caption.Convert(vm.PlatformRole,typeof(string),null!,CultureInfo.InvariantCulture));
        vm.ApplyCommunityProfile("alice",new(false,true));
        Assert.AreEqual("小区团长",caption.Convert(vm.PlatformRole,typeof(string),null!,CultureInfo.InvariantCulture));
        CollectionAssert.AreEqual(new[]{"Registered"},vm.User.Roles);
        vm.ApplyCommunityProfile("alice",new(false,false));
        Assert.AreEqual("注册客户",caption.Convert(vm.PlatformRole,typeof(string),null!,CultureInfo.InvariantCulture));
    }
    [TestMethod]
    public void SwitchingAccountOrClearingBackendScopeCannotKeepPreviousCaptainCaption()
    {
        var vm=Profile();vm.User=new() {UserId="alice",PreferredUsername="alice",Roles=["Registered"]};
        vm.ApplyCommunityProfile("alice",new(false,true));Assert.AreEqual(CommunityCaptainRole.SystemName,vm.PlatformRole);
        vm.User=new() {UserId="bob",PreferredUsername="bob",Roles=["Registered"]};Assert.AreEqual("Registered",vm.PlatformRole);
        vm.ApplyCommunityProfile("bob",new(false,true));vm.ClearCommunityProfile();Assert.AreEqual("Registered",vm.PlatformRole);
        vm.User=new() {UserId="guest",IsGuest=true,Roles=["Guests"]};Assert.AreEqual("游客",vm.PlatformRole);
    }
}
