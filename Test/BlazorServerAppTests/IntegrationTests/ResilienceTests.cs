using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using BlazorServerAppTests.UnitTests;
using States = Dilan.GrpcServiceDiscovery.Grpc.ServiceDiscoveryClient.States;

namespace BlazorServerAppTests.IntegrationTests
{
    /// <summary>
    /// The client with a real server that stops, restarts or hangs.
    /// </summary>
    public sealed class ResilienceTests : IDisposable
    {
        private static readonly TimeSpan Patience = TimeSpan.FromSeconds(20);

        private static int _nextPort = 9500;

        private readonly ServiceConfigurationOptions _options = new()
        {
            // Another one for each test: the port of a stopped server takes a while to be free.
            Port = StaticHelpers.GetAvailablePort(Interlocked.Add(ref _nextPort, 10)),
            EnableAutoDiscover = false,
            UseSecureConnection = false,
            TimeOutInSeconds = 60
        };
        private readonly List<IDisposable> _disposables = new();

        private ServiceDiscoveryServer StartServer()
        {
            var server = new ServiceDiscoveryServer(
                Mock.Of<ILogger<ServiceDiscoveryServer>>(), new ServerManagerLogic(_options), _options, Mock.Of<IMulticastClient>());
            _disposables.Add(server);
            server.Start();
            return server;
        }

        private ServiceDiscoveryClient CreateClient(string name, int callbackPort, Action<ClientConfigurationOptions>? configure = null,
            params IMetadataProvider[] metadata)
        {
            var options = new ClientConfigurationOptions
            {
                DiscoveryServerHost = "127.0.0.1",
                Port = _options.Port,
                ServiceName = name,
                ServiceAddress = "10.0.0.1",
                CallbackPort = callbackPort,
                RequestTimeoutSeconds = 2
            };
            configure?.Invoke(options);
            var client = new ServiceDiscoveryClient(
                new RecordingLogger<ServiceDiscoveryClient>(), options, Mock.Of<IMulticastClient>(), metadata);
            _disposables.Insert(0, client);
            return client;
        }

        private async Task<ServiceDiscoveryClient> Connect(string name, int callbackPort, Action<ClientConfigurationOptions>? configure = null)
        {
            var client = CreateClient(name, callbackPort, configure);
            await client.Start();
            Assert.True(SpinWait.SpinUntil(() => client.State == States.Connected, Patience));
            return client;
        }

        [Fact]
        public async Task WhenTheServerStopsThenTheKnownInstancesAreUsed()
        {
            var server = StartServer();
            await Connect("Orders", 1);
            await Connect("Orders", 2);
            var caller = await Connect("Caller", 3);

            Assert.False((await caller.GetService("Orders")).FromCache);

            // GetService asks for the whole list in the background.
            await Task.Delay(1000, TestContext.Current.CancellationToken);
            await server.Stop();

            var ports = new HashSet<int>();

            for (var i = 0; i < 4; i++)
            {
                var one = await caller.GetService("orders");
                Assert.True(one.Ok, one.Error);
                Assert.True(one.FromCache);
                Assert.Equal("RoundRobin", one.Strategy);
                ports.Add(one.Service.ServicePort);
            }

            Assert.Equal(new[] { 1, 2 }, ports.Order());

            var all = await caller.FindService("Orders");
            Assert.True(all.Ok && all.FromCache);
            Assert.Equal(2, all.Services.Count);

            // What was never found cannot be known.
            Assert.False((await caller.GetService("Missing")).Ok);
        }

        [Fact]
        public async Task WhenTheCacheIsDisabledThenAStoppedServerIsAnError()
        {
            var server = StartServer();
            var caller = await Connect("Caller", 3, n => n.CacheMaxAgeSeconds = 0);
            Assert.True((await caller.FindService("Caller")).Ok);

            await server.Stop();

            Assert.False((await caller.FindService("Caller")).Ok);
            Assert.False((await caller.GetService("Caller")).Ok);
        }

        [Fact]
        public async Task WhenTheServerRestartsEmptyThenTheKnownInstancesAreUsedUntilTheyRegister()
        {
            var server = StartServer();
            var caller = await Connect("Caller", 3);
            await server.RegisterService(new ServiceDto { ServiceName = "Orders", ServicePort = 1, HealthState = EnumServiceHealth.Healthy }, null!);

            Assert.Single((await caller.FindService("Orders")).Services);

            server.Dispose();
            var restarted = StartServer();
            Assert.True(SpinWait.SpinUntil(() => restarted.ServiceDictionary.Values.Any(n => n.ServiceName == "Caller"), Patience));

            var found = await caller.FindService("Orders");
            var one = await caller.GetService("Orders");

            Assert.True(found.FromCache && one.FromCache);
            Assert.Equal(1, one.Service.ServicePort);
        }

        [Fact]
        public async Task WhenTheClientStopsThenItIsNotHandedOutAnymore()
        {
            var server = StartServer();
            var client = await Connect("Orders", 1);
            var caller = await Connect("Caller", 3);
            Assert.True((await caller.GetService("Orders")).Ok);

            await client.Stop();

            Assert.Equal(States.NotConnected, client.State);
            Assert.Equal(EnumServiceHealth.Offline, server.ServiceDictionary.Values.Single(n => n.ServiceName == "Orders").HealthState);
            Assert.False((await caller.GetService("Orders")).Ok);
        }

        [Fact]
        public async Task WhenTheClientStartsAgainThenItRegisters()
        {
            StartServer();
            var client = await Connect("Orders", 1);
            await client.Stop();
            await client.Start();

            Assert.True(SpinWait.SpinUntil(() => client.State == States.Connected, Patience));
        }

        [Fact]
        public async Task WhenMetadataCannotBeReadThenItRegistersAnyway()
        {
            var server = StartServer();
            var broken = new Mock<IMetadataProvider>();
            broken.Setup(n => n.GetMetadata()).Throws(new InvalidOperationException("broken"));
            var repeated = new Mock<IMetadataProvider>();
            repeated.Setup(n => n.GetMetadata()).Returns(new Dictionary<string, string> { ["a"] = "2", ["b"] = null! });
            var client = CreateClient("Orders", 1, null, broken.Object, repeated.Object);
            client.ExtraData["a"] = "1";

            await client.Start();

            Assert.Equal(States.Connected, client.State);
            Assert.Equal("2", server.ServiceDictionary.Values.Single().Metadata["a"]);
        }

        [Fact]
        public async Task WhenTheServerHangsThenTheClientDoesNot()
        {
            // Accepts connections and never answers.
            var listener = new TcpListener(IPAddress.Loopback, _options.Port);
            listener.Start();
            var client = CreateClient("Orders", 1, n => n.RequestTimeoutSeconds = 1);
            var watch = Stopwatch.StartNew();

            await client.Start();
            var search = await client.FindService("Orders");

            Assert.False(search.Ok);
            Assert.Equal(States.Connecting, client.State);
            Assert.True(watch.Elapsed < TimeSpan.FromSeconds(8), watch.Elapsed.ToString());

            // When a good server takes its place the client connects by itself.
            listener.Stop();
            StartServer();
            Assert.True(SpinWait.SpinUntil(() => client.State == States.Connected, Patience));
        }

        public void Dispose() => _disposables.ForEach(n => n.Dispose());
    }
}
