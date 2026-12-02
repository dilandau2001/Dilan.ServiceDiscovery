namespace BlazorServerAppTests.IntegrationTests
{
    /// <summary>
    /// A real server with three registered instances of different weight.
    /// </summary>
    public sealed class LoadBalancingIntegrationTests : IAsyncLifetime
    {
        private readonly ServiceConfigurationOptions _options;
        private readonly ServiceDiscoveryServer _server;
        private readonly List<ServiceDiscoveryClient> _instances = new();
        private readonly ServiceDiscoveryClient _caller;

        public LoadBalancingIntegrationTests(ITestOutputHelper output)
        {
            var logs = new XUnitLoggerProvider(output);
            _options = new ServiceConfigurationOptions
            {
                Port = StaticHelpers.GetAvailablePort(9500),
                EnableAutoDiscover = false,
                RefreshTimeInSeconds = 1
            };

            var multicast = new MulticastClient(logs.CreateLogger<MulticastClient>());
            _server = new ServiceDiscoveryServer(
                logs.CreateLogger<ServiceDiscoveryServer>(),
                new ServerManagerLogic(_options),
                _options,
                multicast);

            for (var weight = 1; weight <= 3; weight++)
            {
                _instances.Add(new ServiceDiscoveryClient(
                    logs.CreateLogger<ServiceDiscoveryClient>(),
                    new ClientConfigurationOptions
                    {
                        DiscoveryServerHost = "localhost",
                        Port = _options.Port,
                        ServiceName = "Orders",
                        ServiceAddress = "127.0.0.1",
                        CallbackPort = 7000 + weight,
                        Weight = weight
                    },
                    multicast,
                    new List<IMetadataProvider> { new SystemInfoMetadataProvider() }));
            }

            _caller = new ServiceDiscoveryClient(
                logs.CreateLogger<ServiceDiscoveryClient>(),
                new ClientConfigurationOptions { DiscoveryServerHost = "localhost", Port = _options.Port, ServiceName = "Caller" },
                multicast,
                new List<IMetadataProvider>());
        }

        public async ValueTask InitializeAsync()
        {
            _server.Start();

            foreach (var instance in _instances.Append(_caller))
            {
                await instance.Start();
            }

            Assert.True(SpinWait.SpinUntil(
                () => _instances.Append(_caller).All(n => n.State == ServiceDiscoveryClient.States.Connected) &&
                      _server.ServiceDictionary.Values.Count(n => n.LoadWeight > 1) == 2,
                TimeSpan.FromSeconds(15)));
        }

        [Fact]
        public async Task WeightedRoundRobinFollowsTheWeightsOfTheClients()
        {
            _options.LoadBalancingStrategy = LoadBalancingStrategy.WeightedRoundRobin;
            var counts = new Dictionary<int, int>();

            for (var i = 0; i < 60; i++)
            {
                var response = await _caller.GetService("orders");
                Assert.True(response.Ok, response.Error);
                Assert.Equal("WeightedRoundRobin", response.Strategy);
                counts[response.Service.ServicePort] = counts.GetValueOrDefault(response.Service.ServicePort) + 1;
            }

            Assert.Equal(10, counts[7001]);
            Assert.Equal(20, counts[7002]);
            Assert.Equal(30, counts[7003]);
            Assert.Equal(60, _server.ServiceDictionary.Values.Sum(n => n.Assignments));
        }

        [Fact]
        public async Task LeastConnectionsAvoidsTheInstanceWithTrackedRequests()
        {
            _options.LoadBalancingOverrides = new Dictionary<string, LoadBalancingStrategy> { ["Orders"] = LoadBalancingStrategy.LeastConnections };
            var busy = _instances[2];
            var requests = Enumerable.Range(0, 50).Select(_ => busy.TrackRequest()).ToList();

            // The load arrives with the next registration.
            Assert.True(SpinWait.SpinUntil(
                () => _server.ServiceDictionary.Values.Any(n => n.Port == 7003 && n.ActiveRequests == 50),
                TimeSpan.FromSeconds(10)));

            for (var i = 0; i < 20; i++)
            {
                var response = await _caller.GetService("Orders");
                Assert.True(response.Ok, response.Error);
                Assert.NotEqual(7003, response.Service.ServicePort);
            }

            requests.ForEach(n => n.Dispose());
        }

        [Fact]
        public async Task WhenTheServiceDoesNotExistThenThereIsNoInstance()
        {
            var response = await _caller.GetService("Missing");

            Assert.False(response.Ok);
            Assert.Contains("Missing", response.Error);
        }

        public async ValueTask DisposeAsync()
        {
            foreach (var instance in _instances.Append(_caller))
            {
                await instance.Stop();
                instance.Dispose();
            }

            _server.Dispose();
        }
    }
}
