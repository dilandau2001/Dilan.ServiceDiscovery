using Grpc.Core;

namespace BlazorServerAppTests.UnitTests
{
    public class ServerLoadBalancingTests
    {
        private readonly RecordingLogger<ServiceDiscoveryServer> _logger = new();
        private readonly Mock<IServerManagerLogic> _logic = new();
        private readonly Mock<ILoadBalancer> _balancer = new();
        private readonly ServiceConfigurationOptions _options = new();

        private ServiceDiscoveryServer Create() =>
            new(_logger, _logic.Object, _options, Mock.Of<IMulticastClient>(), _balancer.Object);

        [Fact]
        public async Task TheChosenInstanceIsReturnedWithTheStrategyOfTheService()
        {
            var candidates = new List<ServiceModel> { new() { Id = "a", ServiceName = "Orders", Address = "host", Port = 7 } };
            _logic.Setup(n => n.FindService("Orders", "Prod")).Returns(candidates);
            _balancer.Setup(n => n.Select(candidates, LoadBalancingStrategy.LeastConnections, "orders|prod", ""))
                .Returns(candidates[0]);
            _options.LoadBalancingOverrides = new Dictionary<string, LoadBalancingStrategy> { ["orders"] = LoadBalancingStrategy.LeastConnections };
            using var sut = Create();

            var response = await sut.GetService(new GetServiceRequest { Name = "Orders", Scope = "Prod" }, new FakeCallContext());

            Assert.True(response.Ok);
            Assert.Equal("host", response.Service.ServiceHost);
            Assert.Equal(7, response.Service.ServicePort);
            Assert.Equal("LeastConnections", response.Strategy);
        }

        [Fact]
        public async Task WhenNothingIsAvailableThenTheErrorSaysWhat()
        {
            _logic.Setup(n => n.FindService("Orders", "Prod")).Returns(new List<ServiceModel>());
            using var sut = Create();

            var response = await sut.GetService(new GetServiceRequest { Name = "Orders", Scope = "Prod" }, new FakeCallContext());

            Assert.False(response.Ok);
            Assert.Null(response.Service);
            Assert.Contains("'Orders' in scope 'Prod'", response.Error);
        }

        [Fact]
        public async Task ConsistentHashWithoutKeyUsesTheAddressOfTheCaller()
        {
            _options.LoadBalancingStrategy = LoadBalancingStrategy.ConsistentHash;
            _logic.Setup(n => n.FindService(It.IsAny<string>(), It.IsAny<string>())).Returns(new List<ServiceModel>());
            using var sut = Create();

            await sut.GetService(new GetServiceRequest { Name = "a" }, new FakeCallContext(peer: "ipv4:10.1.2.3:5555"));
            await sut.GetService(new GetServiceRequest { Name = "a", Key = "user" }, new FakeCallContext(peer: "ipv4:10.1.2.3:5555"));

            _balancer.Verify(n => n.Select(It.IsAny<IReadOnlyList<ServiceModel>>(), LoadBalancingStrategy.ConsistentHash, "a|", "10.1.2.3"));
            _balancer.Verify(n => n.Select(It.IsAny<IReadOnlyList<ServiceModel>>(), LoadBalancingStrategy.ConsistentHash, "a|", "user"));
        }

        [Fact]
        public async Task WhenTheBalancerFailsThenTheErrorIsReturned()
        {
            _logic.Setup(n => n.FindService(It.IsAny<string>(), It.IsAny<string>())).Throws(new InvalidOperationException("boom"));
            using var sut = Create();

            var response = await sut.GetService(new GetServiceRequest { Name = "a" }, new FakeCallContext());

            Assert.False(response.Ok);
            Assert.Equal("boom", response.Error);
        }

        [Fact]
        public async Task WhenTheKeyIsWrongThenTheCallIsRejected()
        {
            _options.ApiKey = "secret";
            using var sut = Create();

            var error = await Assert.ThrowsAsync<RpcException>(
                () => sut.GetService(new GetServiceRequest { Name = "a" }, new FakeCallContext("wrong")));

            Assert.Equal(StatusCode.Unauthenticated, error.StatusCode);
            _logic.Verify(n => n.FindService(It.IsAny<string>(), It.IsAny<string>()), Times.Never);
        }

        [Fact]
        public void TheOverridesAreNotCaseSensitiveEvenWhenAssigned()
        {
            var options = new ServiceConfigurationOptions
            {
                LoadBalancingStrategy = LoadBalancingStrategy.Random,
                LoadBalancingOverrides = new Dictionary<string, LoadBalancingStrategy> { ["Orders"] = LoadBalancingStrategy.Principal }
            };

            Assert.Equal(LoadBalancingStrategy.Principal, options.GetLoadBalancingStrategy("ORDERS"));
            Assert.Equal(LoadBalancingStrategy.Random, options.GetLoadBalancingStrategy("other"));
            Assert.Equal(LoadBalancingStrategy.Random, options.GetLoadBalancingStrategy(null!));

            options.LoadBalancingOverrides = null!;
            Assert.Empty(options.LoadBalancingOverrides);
        }

        [Theory]
        [InlineData("ipv4:10.0.0.5:51234", "10.0.0.5")]
        [InlineData("ipv6:[::1]:51234", "::1")]
        [InlineData("ipv6:%5B::1%5D:1", "::1")]
        [InlineData("10.0.0.5:80", "10.0.0.5")]
        [InlineData("fe80::1", "fe80::1")]
        [InlineData("[broken", "")]
        [InlineData("", "")]
        [InlineData(null, "")]
        public void ThePortIsRemovedFromThePeer(string? peer, string expected)
        {
            Assert.Equal(expected, StaticHelpers.GetPeerHost(peer!));
        }
    }
}
