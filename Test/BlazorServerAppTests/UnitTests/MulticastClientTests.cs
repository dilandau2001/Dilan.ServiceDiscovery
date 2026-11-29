using System.Net;
using System.Net.Sockets;
using System.Text;

namespace BlazorServerAppTests.UnitTests
{
    /// <summary>
    /// Behaviour that does not depend on the network allowing multicast.
    /// </summary>
    public class MulticastClientTests
    {
        private readonly RecordingLogger<MulticastClient> _logger = new();

        [Fact]
        public void BeforeStartingItIsDisabledAndStopDoesNothing()
        {
            using var sut = new MulticastClient(_logger);

            sut.StopService();

            Assert.False(sut.Enabled);
            Assert.True(_logger.Has(LogLevel.Debug, "Not Started"));
        }

        [Fact]
        public void WhenNoGroupWasJoinedThenSendingToItOnlyWarns()
        {
            using var sut = new MulticastClient(_logger);

            sut.Send("data", 5000);

            Assert.True(_logger.Has(LogLevel.Warning, "JoinMulticastGroup"));
        }

        [Fact]
        public void WhenGroupIsInvalidThenItDoesNotStart()
        {
            using var sut = new MulticastClient(_logger);

            var started = sut.StartService(StaticHelpers.GetAvailablePort(9400), "not-an-address");

            Assert.False(started);
            Assert.False(sut.Enabled);
            Assert.True(_logger.Has(LogLevel.Error));

            sut.Send("data", 5000);
        }

        [Fact]
        public void WhenAddressIsInvalidThenSendingIsLogged()
        {
            using var sut = new MulticastClient(_logger);

            sut.Send("data", "not-an-address", 5000);

            Assert.True(_logger.Has(LogLevel.Error));
        }

        [Fact]
        public async Task SendingToAnAddressDeliversTheText()
        {
            using var receiver = new UdpClient(new IPEndPoint(IPAddress.Loopback, 0));
            var port = ((IPEndPoint)receiver.Client.LocalEndPoint!).Port;
            using var sut = new MulticastClient(_logger);

            sut.Send("data", "127.0.0.1", port);
            var received = await receiver.ReceiveAsync(TestContext.Current.CancellationToken)
                .AsTask()
                .WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken);

            Assert.Equal("data", Encoding.ASCII.GetString(received.Buffer));
        }
    }
}
