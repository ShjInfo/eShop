using eShop.Identity.API.Services;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using System.Linq;

namespace Identity.UnitTests;

[TestClass]
public class MachineBindingPolicyTests
{
    [TestMethod]
    public void NineteenDistinctMachinesDoNotWarn()
    {
        var ids = Enumerable.Range(1, 18).Select(i => $"machine-{i}");
        var result = MachineBindingPolicy.Evaluate(ids, "machine-19", 20);
        Assert.AreEqual(19, result.DistinctMachineCount);
        Assert.IsFalse(result.Warning);
    }

    [TestMethod]
    public void TwentyDistinctMachinesWarn()
    {
        var ids = Enumerable.Range(1, 19).Select(i => $"machine-{i}");
        var result = MachineBindingPolicy.Evaluate(ids, "machine-20", 20);
        Assert.AreEqual(20, result.DistinctMachineCount);
        Assert.IsTrue(result.Warning);
    }

    [TestMethod]
    public void DuplicateMachineIdsCountOnce()
    {
        var result = MachineBindingPolicy.Evaluate(new[] { "machine-1", "machine-1", "machine-2" }, "machine-2", 3);
        Assert.AreEqual(2, result.DistinctMachineCount);
        Assert.IsFalse(result.Warning);
    }
}
