using eShop.ClientApp.Services.Pos;
using Microsoft.Maui.Networking;

namespace ClientApp.UnitTests.Services.Pos;

[TestClass]
public sealed class PosNetworkMonitorTests
{
    [TestMethod]
    public void DeniedListenerIsRemovedAndDoesNotClaimTheBackendIsOffline()
    {
        var connectivity = new FakeConnectivity { DenySubscribe = true };
        var errors = new List<Exception>();
        var monitor = new PosNetworkMonitor(connectivity, errors.Add);
        monitor.Start((_, _) => Assert.Fail("Failed subscription must not retain a handler"));
        Assert.AreEqual(NetworkAccess.Unknown, monitor.Access);
        Assert.IsFalse(monitor.IsOffline);
        Assert.AreEqual(0, connectivity.Subscribers);
        Assert.HasCount(1, errors);
        monitor.Stop();
        // A later appearance may subscribe successfully after an OS/environment change.
        connectivity.DenySubscribe = false;connectivity.CurrentAccess = NetworkAccess.None;
        monitor.Start((_, _) => { });
        Assert.IsTrue(monitor.IsOffline);
        Assert.AreEqual(1, connectivity.Subscribers);
        monitor.Stop();Assert.AreEqual(0, connectivity.Subscribers);
    }

    [TestMethod]
    public void DeniedQueryIsUnknownAndIsNotRepeatedForEachQueuePoll()
    {
        var connectivity = new FakeConnectivity { DenyQuery = true };
        var monitor = new PosNetworkMonitor(connectivity);
        Assert.AreEqual(NetworkAccess.Unknown, monitor.Access);
        Assert.IsFalse(monitor.IsOffline);
        Assert.AreEqual(1, connectivity.Queries);
    }

    [TestMethod]
    public void RepeatedStartAndStopDoNotDuplicateReconnectCallbacks()
    {
        var connectivity = new FakeConnectivity();var monitor = new PosNetworkMonitor(connectivity);
        var callbacks = 0;EventHandler<ConnectivityChangedEventArgs> handler = (_, _) => callbacks++;
        monitor.Start(handler);monitor.Start(handler);
        connectivity.Notify();Assert.AreEqual(1, callbacks);
        monitor.Stop();monitor.Stop();connectivity.Notify();Assert.AreEqual(1, callbacks);
        monitor.Start(handler);connectivity.Notify();Assert.AreEqual(2, callbacks);
        monitor.Stop();Assert.AreEqual(0, connectivity.Subscribers);
    }

    [TestMethod]
    public void UnrelatedProgrammingErrorsAreNotTreatedAsMissingOsAccess()
    {
        var monitor = new PosNetworkMonitor(new FakeConnectivity { UnexpectedQueryFailure = true });
        Assert.ThrowsExactly<InvalidOperationException>(() => _ = monitor.Access);
    }

    private sealed class FakeConnectivity : IConnectivity
    {
        private EventHandler<ConnectivityChangedEventArgs>? _changed;
        public bool DenySubscribe, DenyQuery, UnexpectedQueryFailure;
        public int Queries, Subscribers;
        public NetworkAccess CurrentAccess = NetworkAccess.Internet;
        public NetworkAccess NetworkAccess
        {
            get
            {
                Queries++;
                if (DenyQuery) throw new UnauthorizedAccessException("OS network profile unavailable");
                if (UnexpectedQueryFailure) throw new InvalidOperationException("Unexpected failure");
                return CurrentAccess;
            }
        }
        public IEnumerable<ConnectionProfile> ConnectionProfiles => [];
        public event EventHandler<ConnectivityChangedEventArgs> ConnectivityChanged
        {
            add
            {
                _changed += value;Subscribers++;
                if (DenySubscribe) throw new UnauthorizedAccessException("OS network listener unavailable");
            }
            remove { _changed -= value;Subscribers--; }
        }
        public void Notify() => _changed?.Invoke(this, new ConnectivityChangedEventArgs(CurrentAccess, []));
    }
}
