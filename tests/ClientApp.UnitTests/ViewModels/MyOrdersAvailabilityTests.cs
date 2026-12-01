using System.Reflection;
using ClientApp.UnitTests.Mocks;
using eShop.ClientApp.Exceptions;
using eShop.ClientApp.Models.Orders;
using eShop.ClientApp.Services.AppEnvironment;
using eShop.ClientApp.Services.Order;

namespace ClientApp.UnitTests.ViewModels;

[TestClass]
public class MyOrdersAvailabilityTests
{
    [TestMethod]
    [DataRow(true)]
    [DataRow(false)]
    public async Task UnavailablePlatformOrdersStayOnPageAndClearPriorRows(bool authentication)
    {
        var orders=DispatchProxy.Create<IOrderService,UnavailableService>();
        ((UnavailableService)(object)orders).Failure=authentication
            ? new ServiceAuthenticationException("expired") : new HttpRequestException("offline");
        var environment=DispatchProxy.Create<IAppEnvironmentService,UnavailableService>();
        ((UnavailableService)(object)environment).OrderService=orders;
        var vm=new MyOrdersViewModel(environment,new MockNavigationService(),null!);
        vm.ApplyQueryAttributes(new Dictionary<string,object>{{"Address","1"}});
        vm.Orders.Add(new Order());
        await vm.RefreshCommand.ExecuteAsync(null);
        Assert.IsEmpty(vm.Orders);
        Assert.IsFalse(vm.IsBusy);
        Assert.Contains(authentication?"认证失败":"暂时无法加载",vm.OrderNotice);
    }

    public class UnavailableService : DispatchProxy
    {
        public IOrderService? OrderService;
        public Exception? Failure;
        protected override object? Invoke(MethodInfo? method,object?[]? args)=>method?.Name switch
        {
            "get_OrderService"=>OrderService,
            "GetOrdersAsync"=>Task.FromException<IEnumerable<Order>>(Failure!),
            _=>throw new NotSupportedException(method?.Name)
        };
    }
}
