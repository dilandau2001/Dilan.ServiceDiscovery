using Grpc.Core;

namespace BlazorServerAppTests.UnitTests
{
    /// <summary>
    /// Clean up, limits and keys of the registry.
    /// </summary>
    public sealed class RegistryLimitsTests : IDisposable
    {
        private readonly ServiceConfigurationOptions _options = new() { TimeOutCheckingTimeMs = 60000, RemoveOfflineAfterSeconds = 100 };
        private readonly ServerManagerLogic _logic;
        private readonly ServiceDiscoveryServer _server;

        public RegistryLimitsTests()
        {
            _logic = new ServerManagerLogic(_options);
            _server = new ServiceDiscoveryServer(
                Mock.Of<ILogger<ServiceDiscoveryServer>>(), _logic, _options, Mock.Of<IMulticastClient>());
        }

        private static ServiceDto Dto(string name = "svc", int port = 1, string scope = "", EnumServiceHealth health = EnumServiceHealth.Healthy) =>
            new() { ServiceName = name, ServiceHost = "host", ServicePort = port, Scope = scope, HealthState = health };

        [Theory]
        [InlineData(99, true, 100, true)]
        [InlineData(101, true, 100, false)]
        [InlineData(101, false, 100, true)]
        [InlineData(100000, true, 0, true)]
        public void OfflineInstancesAreRemovedAfterSomeTime(int secondsAgo, bool enabled, int limit, bool kept)
        {
            _options.RemoveOfflineAfterSeconds = limit;
            var model = _logic.AddOrUpdate(Dto(health: EnumServiceHealth.Offline));
            model.Enabled = enabled;
            model.LastRefreshTime = DateTimeOffset.Now.AddSeconds(-secondsAgo);
            _logic.ForceRefresh();
            Assert.Equal(kept, _logic.ServiceDictionary.Count == 1);
        }

        [Fact]
        public void RemovingIsNotifiedAndTheInstanceCanComeBack()
        {
            var model = _logic.AddOrUpdate(Dto(health: EnumServiceHealth.Offline));
            model.LastRefreshTime = DateTimeOffset.Now.AddSeconds(-101);
            var changes = 0;
            _logic.ServiceModelListChanged += (_, _) => changes++;

            _logic.ForceRefresh();
            Assert.Equal(1, changes);

            _logic.AddOrUpdate(Dto());
            Assert.Single(_logic.FindService("svc"));
        }

        [Fact]
        public void AvailableInstancesStayOrderedWhileTheyComeAndGo()
        {
            foreach (var port in new[] { 5, 1, 3, 2, 4 })
                _logic.AddOrUpdate(Dto(port: port));

            _logic.AddOrUpdate(Dto(port: 3, health: EnumServiceHealth.Unhealthy));
            Assert.Equal(new[] { 1, 2, 4, 5 }, _logic.FindService("SVC").Select(n => n.Port));

            _logic.AddOrUpdate(Dto(port: 3));
            Assert.Equal(new[] { 1, 2, 3, 4, 5 }, _logic.FindService("svc").Select(n => n.Port));
        }

        [Fact]
        public void WhenThePrincipalChangesItsScopeThenTheOldScopeGetsAnother()
        {
            Assert.True(_logic.AddOrUpdate(Dto(port: 1, scope: "a")).Principal);
            Assert.False(_logic.AddOrUpdate(Dto(port: 2, scope: "a")).Principal);

            Assert.True(_logic.AddOrUpdate(Dto(port: 1, scope: "b")).Principal);
            Assert.True(_logic.AddOrUpdate(Dto(port: 2, scope: "a")).Principal);
        }

        [Fact]
        public async Task AbnormalRegistrationsAreRejected()
        {
            _options.MaxInstances = 1;
            var big = Dto();
            big.Metadata["x"] = new string('x', 70000);

            Assert.False((await _server.RegisterService(big, null!)).Ok);
            Assert.False((await _server.RegisterService(Dto(name: new string('n', 257)), null!)).Ok);
            Assert.False((await _server.RegisterService(Dto(port: 70000), null!)).Ok);
            Assert.Empty(_logic.ServiceDictionary);

            Assert.True((await _server.RegisterService(Dto(), null!)).Ok);
            Assert.Contains("maximum", (await _server.RegisterService(Dto(port: 2), null!)).Error);

            // The ones already registered keep working.
            Assert.True((await _server.RegisterService(Dto(), null!)).Ok);
        }

        private async Task<bool> CanRegister(string service, string? key) =>
            await Allowed(() => _server.RegisterService(Dto(service), new FakeCallContext(key)));

        private async Task<bool> CanSearch(string? key) =>
            await Allowed(() => _server.FindService(new FindServiceRequest { Name = "x" }, new FakeCallContext(key))) &&
            await Allowed(() => _server.GetService(new GetServiceRequest { Name = "x" }, new FakeCallContext(key)));

        private static async Task<bool> Allowed(Func<Task> call)
        {
            try
            {
                await call();
                return true;
            }
            catch (RpcException e) when (e.StatusCode == StatusCode.Unauthenticated)
            {
                return false;
            }
        }

        [Fact]
        public async Task AServiceWithItsOwnKeyCannotBeImpersonated()
        {
            _options.ApiKey = "shared";
            _options.ServiceApiKeys = new Dictionary<string, string> { ["Orders"] = "orders-key", ["Broken"] = "" };

            Assert.True(await CanRegister("orders", "orders-key"));
            Assert.False(await CanRegister("ORDERS", "shared"));
            Assert.False(await CanRegister("Orders", null));
            Assert.False(await CanRegister("Broken", ""));
            Assert.True(await CanRegister("Other", "shared"));
            Assert.False(await CanRegister("Other", "orders-key"));
            Assert.True(await CanSearch("shared"));
            Assert.True(await CanSearch("orders-key"));
            Assert.False(await CanSearch(""));
            Assert.False(await CanSearch(null));
        }

        [Fact]
        public async Task ThePreviousKeyWorksWhileTheClientsChange()
        {
            _options.ApiKey = "new";
            Assert.False(await CanRegister("svc", ""));
            Assert.False(await CanRegister("svc", "old"));

            _options.PreviousApiKey = "old";
            Assert.True(await CanRegister("svc", "old"));
            Assert.True(await CanRegister("svc", "new"));
        }

        public void Dispose() => _server.Dispose();
    }
}
