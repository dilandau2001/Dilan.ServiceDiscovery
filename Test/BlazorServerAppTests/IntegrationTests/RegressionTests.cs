using System.Diagnostics;

namespace BlazorServerAppTests.IntegrationTests
{
    public class RegressionTests
    {
        private readonly XUnitLoggerProvider _loggerProvider;

        public RegressionTests(ITestOutputHelper testOutputHelper)
        {
            _loggerProvider = new XUnitLoggerProvider(testOutputHelper);
        }

        [Theory]
        [InlineData("secret", "secret", true)]
        [InlineData("secret", "wrong", false)]
        [InlineData("secret", "", false)]
        [InlineData("", "", true)]
        public async Task ApiKeyIsCheckedOnlyWhenConfigured(string serverKey, string clientKey, bool accepted)
        {
            var options = new ServiceConfigurationOptions
            {
                Port = StaticHelpers.GetAvailablePort(7500),
                EnableAutoDiscover = false,
                ApiKey = serverKey
            };
            var multicast = new MulticastClient(_loggerProvider.CreateLogger<MulticastClient>());
            using var server = new ServiceDiscoveryServer(
                _loggerProvider.CreateLogger<ServiceDiscoveryServer>(), new ServerManagerLogic(options), options, multicast);
            server.Start();
            using var client = new ServiceDiscoveryClient(
                _loggerProvider.CreateLogger<ServiceDiscoveryClient>(),
                new ClientConfigurationOptions { DiscoveryServerHost = "localhost", Port = options.Port, ApiKey = clientKey },
                multicast,
                new List<IMetadataProvider>());

            await client.Start();
            var result = await client.FindService(client.Options.ServiceName);

            Assert.Equal(accepted, result.Ok);
            Assert.Equal(accepted ? 1 : 0, server.ServiceDictionary.Count);
        }

        [Fact]
        public async Task WhenThereIsNoHostAndNoMulticastThenStartReturns()
        {
            var multicast = new Mock<IMulticastClient>();
            multicast.Setup(n => n.StartService(It.IsAny<int>(), It.IsAny<string>(), It.IsAny<int>())).Returns(false);
            using var client = new ServiceDiscoveryClient(
                _loggerProvider.CreateLogger<ServiceDiscoveryClient>(),
                new ClientConfigurationOptions(),
                multicast.Object,
                new List<IMetadataProvider>());

            await client.Start().WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken);

            Assert.Equal(ServiceDiscoveryClient.States.AutoDiscovering, client.State);
        }

        [Fact]
        public void WhenPrincipalGoesOfflineAndIsRemovedThenAnotherCanBecomePrincipal()
        {
            using var logic = new ServerManagerLogic(new ServiceConfigurationOptions { TimeOutCheckingTimeMs = 100000 });
            var first = logic.AddOrUpdate(Dto(1));
            first.TimeoutTime = DateTimeOffset.Now.AddSeconds(-1);

            // A single pass must both mark it offline and release the token.
            logic.ForceRefresh();
            logic.ServiceDictionary.TryRemove(first.Id, out _);

            Assert.True(logic.AddOrUpdate(Dto(2)).Principal);
        }

        [Fact]
        public void WhenManyServicesRegisterConcurrentlyThenOnlyOneIsPrincipal()
        {
            using var logic = new ServerManagerLogic(new ServiceConfigurationOptions { TimeOutCheckingTimeMs = 10 });

            Parallel.For(0, 500, i => logic.AddOrUpdate(Dto(i)));

            Assert.Single(logic.ServiceDictionary.Values, n => n.Principal);
        }

        [Fact]
        public void WhenScopeAndHostAreMissingThenNothingThrows()
        {
            using var logic = new ServerManagerLogic(new ServiceConfigurationOptions());
            var model = new ServiceModel { ServiceName = "name", Scope = null!, Address = null! };

            var dto = model.ToServiceDto();
            logic.AddOrUpdate(dto);

            Assert.Equal(string.Empty, dto.Scope);
            Assert.Equal(string.Empty, dto.ServiceHost);
        }

        [Fact]
        public void WhenMetadataKeyDisappearsThenItIsRemoved()
        {
            using var logic = new ServerManagerLogic(new ServiceConfigurationOptions());
            var dto = Dto(1);
            dto.Metadata.Add("old", "value");
            var model = logic.AddOrUpdate(dto);

            logic.AddOrUpdate(Dto(1));

            Assert.Empty(model.Metadata);
        }

        [Theory]
        [InlineData(true, 1)]
        [InlineData(false, 0)]
        public void StartAutoDiscoveryAnnouncesWithoutHostingTheService(bool enabled, int joins)
        {
            var options = new ServiceConfigurationOptions
            {
                // A certificate problem would make Start() fail: StartAutoDiscovery must not need it.
                UseSecureConnection = true,
                CertificateIssuerName = "does-not-exist",
                EnableAutoDiscover = enabled
            };
            var multicast = new Mock<IMulticastClient>();
            using var server = new ServiceDiscoveryServer(
                _loggerProvider.CreateLogger<ServiceDiscoveryServer>(), new ServerManagerLogic(options), options, multicast.Object);

            server.StartAutoDiscovery();

            multicast.Verify(
                n => n.JoinMulticastGroup(options.AutoDiscoverMulticastGroup, options.AutoDiscoverPort, It.IsAny<int>()),
                Times.Exactly(joins));
        }

        [Fact]
        public void CpuUsageIsMeasuredBetweenCalls()
        {
            var provider = new SystemInfoMetadataProvider();
            var first = provider.GetMetadata()["Cpu"];

            // Keep a processor busy so there is something to measure.
            var watch = Stopwatch.StartNew();
            while (watch.ElapsedMilliseconds < 500)
            {
            }

            var second = provider.GetMetadata()["Cpu"];

            Assert.Equal(0.0, double.Parse(first.TrimEnd('%')));
            Assert.True(double.Parse(second.TrimEnd('%')) > 0, second);
        }

        [Theory]
        [InlineData("239.1.2.3")]
        [InlineData("239.255.10.20")]
        public void MulticastReachesGroupsOtherThanTheLinkLocalOnes(string group)
        {
            // Environments without multicast cannot run this: check with the default group first.
            Assert.SkipUnless(Delivers("224.0.0.100"), "Multicast is not available here.");

            Assert.True(Delivers(group));
        }

        private bool Delivers(string group)
        {
            using var receiver = new MulticastClient(_loggerProvider.CreateLogger<MulticastClient>());
            using var sender = new MulticastClient(_loggerProvider.CreateLogger<MulticastClient>());
            var port = StaticHelpers.GetAvailablePort(8700);
            using var received = new ManualResetEventSlim();
            receiver.DataReceived += (_, e) =>
            {
                if (e.Message == group)
                {
                    received.Set();
                }
            };

            if (!receiver.StartService(port, group) || !sender.JoinMulticastGroup(group, port))
                return false;

            sender.Send(group, port);
            var result = received.Wait(TimeSpan.FromSeconds(3), TestContext.Current.CancellationToken);
            receiver.StopService();
            return result;
        }

        [Fact]
        public void StopServiceIsFastAndCanBeRestarted()
        {
            using var multicast = new MulticastClient(_loggerProvider.CreateLogger<MulticastClient>());
            var port = StaticHelpers.GetAvailablePort(8500);

            if (!multicast.StartService(port, "224.0.0.1"))
                return;

            var watch = Stopwatch.StartNew();
            multicast.StopService();

            Assert.True(watch.Elapsed < TimeSpan.FromSeconds(1));
            Assert.True(multicast.StartService(port, "224.0.0.1"));
        }

        private static ServiceDto Dto(int port) => new ServiceDto
        {
            ServiceName = "name",
            ServiceHost = "localhost",
            ServicePort = port,
            HealthState = EnumServiceHealth.Healthy,
            Scope = "scope"
        };
    }
}
