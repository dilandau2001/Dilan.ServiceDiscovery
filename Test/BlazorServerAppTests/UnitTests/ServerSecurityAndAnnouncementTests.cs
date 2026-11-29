using System.Collections.Concurrent;
using Grpc.Core;

namespace BlazorServerAppTests.UnitTests
{
    public class ServerSecurityAndAnnouncementTests
    {
        private readonly RecordingLogger<ServiceDiscoveryServer> _logger = new();
        private readonly Mock<IServerManagerLogic> _logic = new();
        private readonly Mock<IMulticastClient> _multicast = new();

        private ServiceDiscoveryServer Create(ServiceConfigurationOptions options) =>
            new(_logger, _logic.Object, options, _multicast.Object);

        [Fact]
        public async Task WhenKeyMatchesThenTheCallIsAccepted()
        {
            _logic.Setup(n => n.AddOrUpdate(It.IsAny<ServiceDto>()))
                .Returns(new ServiceModel { Id = "id", Principal = true });
            using var sut = Create(new ServiceConfigurationOptions { ApiKey = "secret", RefreshTimeInSeconds = 7 });

            var response = await sut.RegisterService(new ServiceDto(), new FakeCallContext("secret"));

            Assert.True(response.Ok);
            Assert.Equal("id", response.ServiceId);
            Assert.True(response.Principal);
            Assert.Equal(7, response.RefreshRateSeconds);
        }

        [Theory]
        [InlineData(null)]
        [InlineData("")]
        [InlineData("secreT")]
        [InlineData("secre")]
        [InlineData("secretsecret")]
        public async Task WhenKeyDoesNotMatchThenBothCallsAreRejected(string? key)
        {
            using var sut = Create(new ServiceConfigurationOptions { ApiKey = "secret" });

            var register = await Assert.ThrowsAsync<RpcException>(
                () => sut.RegisterService(new ServiceDto(), new FakeCallContext(key)));
            var find = await Assert.ThrowsAsync<RpcException>(
                () => sut.FindService(new FindServiceRequest(), new FakeCallContext(key)));

            Assert.Equal(StatusCode.Unauthenticated, register.StatusCode);
            Assert.Equal(StatusCode.Unauthenticated, find.StatusCode);
            _logic.Verify(n => n.AddOrUpdate(It.IsAny<ServiceDto>()), Times.Never);
            _logic.Verify(n => n.FindService(It.IsAny<string>(), It.IsAny<string>()), Times.Never);
        }

        [Fact]
        public async Task WhenServicesAreFoundThenTheyAreReturned()
        {
            _logic.Setup(n => n.FindService("name", ""))
                .Returns(new List<ServiceModel> { new() { ServiceName = "name", Port = 12, Address = "host" } });
            using var sut = Create(new ServiceConfigurationOptions());

            var response = await sut.FindService(new FindServiceRequest { Name = "name" }, new FakeCallContext());

            var service = Assert.Single(response.Services);
            Assert.Equal("host", service.ServiceHost);
            Assert.Equal(12, service.ServicePort);
        }

        [Fact]
        public async Task WhenAutoDiscoveryRunsThenThePortIsAnnouncedUntilStopped()
        {
            var messages = new ConcurrentQueue<string>();
            _multicast.Setup(n => n.Send(It.IsAny<string>(), 4321))
                .Callback((string message, int _) => messages.Enqueue(message));
            using var sut = Create(new ServiceConfigurationOptions
            {
                Port = 1234,
                AutoDiscoverPort = 4321,
                AutoDiscoverFreq = 1
            });

            sut.StartAutoDiscovery();

            Assert.True(SpinWait.SpinUntil(() => !messages.IsEmpty, TimeSpan.FromSeconds(10)));
            Assert.True(messages.TryPeek(out var first));
            Assert.StartsWith("DiscoveryServerIp=", first);
            Assert.EndsWith(";Port=1234", first);

            await sut.Stop();

            // Let an announcement already in flight finish before counting.
            await Task.Delay(200, TestContext.Current.CancellationToken);
            var count = messages.Count;
            await Task.Delay(1500, TestContext.Current.CancellationToken);
            Assert.Equal(count, messages.Count);
        }

        [Fact]
        public void WhenStartedTwiceThenTheSecondCallDoesNothing()
        {
            using var sut = Create(new ServiceConfigurationOptions
            {
                Port = StaticHelpers.GetAvailablePort(9300),
                ApiKey = "secret"
            });

            sut.Start();
            sut.Start();

            _multicast.Verify(n => n.JoinMulticastGroup(It.IsAny<string>(), It.IsAny<int>(), It.IsAny<int>()), Times.Once);
            Assert.True(_logger.Has(LogLevel.Warning, "clear text"));
        }

        [Fact]
        public void WhenDisposedThenTheRegistryIsDisposedAndItsListIsExposed()
        {
            var services = new ConcurrentDictionary<string, ServiceModel>();
            _logic.Setup(n => n.ServiceDictionary).Returns(services);
            var sut = Create(new ServiceConfigurationOptions());

            Assert.Same(services, sut.ServiceDictionary);
            sut.Dispose();

            _logic.Verify(n => n.Dispose(), Times.Once);
        }
    }
}
