using System.Net;
using States = Dilan.GrpcServiceDiscovery.Grpc.ServiceDiscoveryClient.States;

namespace BlazorServerAppTests.UnitTests
{
    /// <summary>
    /// Client behaviour without a server: auto discovery is simulated with a mock and the
    /// connection attempts go to a local port where nobody listens.
    /// </summary>
    public class ServiceDiscoveryClientTests
    {
        private static readonly TimeSpan Patience = TimeSpan.FromSeconds(20);

        private readonly RecordingLogger<ServiceDiscoveryClient> _logger = new();
        private readonly Mock<IMulticastClient> _multicast = new();
        private readonly Mock<IMetadataProvider> _metadata = new();

        public ServiceDiscoveryClientTests()
        {
            _multicast.Setup(n => n.StartService(It.IsAny<int>(), It.IsAny<string>(), It.IsAny<int>())).Returns(true);
            _metadata.Setup(n => n.GetMetadata()).Returns(new Dictionary<string, string> { { "key", "value" } });
        }

        private ServiceDiscoveryClient Create(ClientConfigurationOptions? options = null) =>
            new(_logger, options ?? new ClientConfigurationOptions(), _multicast.Object, new[] { _metadata.Object });

        private static ClientConfigurationOptions UnreachableServer(bool secure = false) => new()
        {
            DiscoveryServerHost = "127.0.0.1",
            Port = StaticHelpers.GetAvailablePort(9100),
            UseSecureConnection = secure,
            ApiKey = "key"
        };

        private void Announce(string message) => _multicast.Raise(
            n => n.DataReceived += null,
            _multicast.Object,
            new MulticastData { Message = message, Source = new IPEndPoint(IPAddress.Loopback, 5000) });

        [Fact]
        public async Task BeforeStartingThereIsNoConnection()
        {
            using var sut = Create();

            await sut.Stop();

            Assert.Equal(States.NotConnected, sut.State);
            Assert.Equal(EnumServiceHealth.Healthy, sut.ServiceHealth);
            Assert.Empty(sut.ExtraData);
        }

        [Fact]
        public async Task WhenNotConnectedThenCallsReturnAnError()
        {
            using var sut = Create();

            var registration = await sut.RegisterService(new ServiceDto());
            var search = await sut.FindService(null);
            var balanced = await sut.GetService(null!, null!, null!);

            Assert.False(registration.Ok);
            Assert.NotEmpty(registration.Error);
            Assert.False(search.Ok);
            Assert.NotEmpty(search.Error);
            Assert.False(balanced.Ok);
            Assert.NotEmpty(balanced.Error);
        }

        [Fact]
        public void TrackedRequestsAreCountedUntilDisposed()
        {
            using var sut = Create();

            Assert.True(double.IsNaN(sut.ResponseTimeMs));
            var first = sut.TrackRequest();
            var second = sut.TrackRequest();
            Assert.Equal(2, sut.ActiveRequests);

            first.Dispose();
            first.Dispose();
            Assert.Equal(1, sut.ActiveRequests);
            Assert.True(sut.ResponseTimeMs >= 0);

            second.Dispose();
            Assert.Equal(0, sut.ActiveRequests);
        }

        [Fact]
        public async Task WhenThereIsNoHostThenItListensUntilStopped()
        {
            var options = new ClientConfigurationOptions { AutoDiscoverPort = 1234, AutoDiscoverMulticastGroup = "239.0.0.1" };
            using var sut = Create(options);

            await sut.Start();
            await sut.Start();

            Assert.Equal(States.AutoDiscovering, sut.State);
            _multicast.Verify(n => n.StartService(1234, "239.0.0.1", It.IsAny<int>()), Times.Once);

            await sut.Stop();

            Assert.Equal(States.NotConnected, sut.State);
            _multicast.Verify(n => n.StopService(), Times.Once);
        }

        [Fact]
        public async Task WhenListeningIsNotPossibleThenItRetries()
        {
            var attempts = 0;
            _multicast.Setup(n => n.StartService(It.IsAny<int>(), It.IsAny<string>(), It.IsAny<int>()))
                .Returns(() => Interlocked.Increment(ref attempts) > 1);
            using var sut = Create();

            await sut.Start();

            Assert.True(SpinWait.SpinUntil(() => Volatile.Read(ref attempts) >= 2, Patience));
            Assert.True(_logger.Has(LogLevel.Error, "multicast group"));
        }

        [Fact]
        public async Task WhenListeningThrowsThenItIsLogged()
        {
            _multicast.Setup(n => n.StartService(It.IsAny<int>(), It.IsAny<string>(), It.IsAny<int>()))
                .Throws(new InvalidOperationException("broken network"));
            using var sut = Create();

            await sut.Start();

            Assert.True(_logger.Has(LogLevel.Error, "broken network"));
        }

        [Theory]
        [InlineData("hello")]
        [InlineData("Other=1;Port=2")]
        [InlineData("DiscoveryServerIp=1.2.3.4;Port=2;More=3")]
        public async Task WhenMessageIsNotAnAnnouncementThenItIsIgnored(string message)
        {
            using var sut = Create();
            await sut.Start();

            Announce(message);

            Assert.Equal(States.AutoDiscovering, sut.State);
            Assert.False(_logger.Has(LogLevel.Error));
        }

        [Fact]
        public async Task WhenAnnouncedPortIsNotANumberThenItIsLogged()
        {
            using var sut = Create();
            await sut.Start();

            Announce("DiscoveryServerIp=1.2.3.4;Port=abc");

            Assert.Equal(States.AutoDiscovering, sut.State);
            Assert.True(_logger.Has(LogLevel.Error));
        }

        [Fact]
        public async Task WhenServerIsAnnouncedThenItTriesToConnect()
        {
            var port = StaticHelpers.GetAvailablePort(9200);
            using var sut = Create();
            await sut.Start();

            Announce($"DiscoveryServerIp=10.0.0.1;Port={port}");

            Assert.True(SpinWait.SpinUntil(() => _logger.Has(LogLevel.Debug, "Result is"), Patience));
            Assert.Equal(States.Connecting, sut.State);
            _multicast.Verify(n => n.StopService(), Times.Once);

            // The address of the sender is used, not the one written in the message.
            Assert.True(_logger.Has(LogLevel.Debug, $"http://127.0.0.1:{port}"));
        }

        [Theory]
        [InlineData(false, "http://")]
        [InlineData(true, "https://")]
        public async Task WhenServerDoesNotAnswerThenItStaysConnecting(bool secure, string scheme)
        {
            var options = UnreachableServer(secure);
            using var sut = Create(options);
            sut.ExtraData.Add("extra", "data");

            await sut.Start();

            Assert.Equal(States.Connecting, sut.State);
            Assert.True(_logger.Has(LogLevel.Debug, $"{scheme}127.0.0.1:{options.Port}"));
            _metadata.Verify(n => n.GetMetadata(), Times.Once);
            _multicast.Verify(n => n.StartService(It.IsAny<int>(), It.IsAny<string>(), It.IsAny<int>()), Times.Never);

            await sut.Stop();

            Assert.Equal(States.NotConnected, sut.State);
        }

        [Fact]
        public async Task WhenConnectionFailsThenItRetriesWithFreshMetadata()
        {
            var calls = 0;
            _metadata.Setup(n => n.GetMetadata())
                .Callback(() => Interlocked.Increment(ref calls))
                .Returns(new Dictionary<string, string>());
            using var sut = Create(UnreachableServer());

            await sut.Start();

            Assert.True(SpinWait.SpinUntil(() => Volatile.Read(ref calls) >= 2, Patience));
        }

        [Fact]
        public async Task WhenDisposedThenAnnouncementsAreIgnored()
        {
            var sut = Create();
            await sut.Start();

            sut.Dispose();
            Announce("DiscoveryServerIp=1.2.3.4;Port=5000");

            Assert.Equal(States.NotConnected, sut.State);
        }
    }
}
