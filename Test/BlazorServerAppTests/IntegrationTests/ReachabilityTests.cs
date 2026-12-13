using System.Net;
using System.Net.Sockets;
using BlazorServerAppTests.UnitTests;
using Grpc.Core;
using Grpc.Net.Client;
using States = Dilan.GrpcServiceDiscovery.Grpc.ServiceDiscoveryClient.States;

namespace BlazorServerAppTests.IntegrationTests
{
    /// <summary>
    /// Clients that cannot connect to an instance that works for the server.
    /// </summary>
    public sealed class ReachabilityTests : IDisposable
    {
        private static int _nextPort = 9800;

        private readonly ServiceConfigurationOptions _options = new()
        {
            Port = StaticHelpers.GetAvailablePort(Interlocked.Add(ref _nextPort, 10)),
            EnableAutoDiscover = false,
            UseSecureConnection = false,
            TimeOutInSeconds = 60
        };
        private readonly List<IDisposable> _disposables = new();
        private readonly ServiceDiscoveryServer _server;

        public ReachabilityTests()
        {
            _server = new ServiceDiscoveryServer(
                Mock.Of<ILogger<ServiceDiscoveryServer>>(), new ServerManagerLogic(_options), _options, Mock.Of<IMulticastClient>());
            _disposables.Add(_server);
            _server.Start();
        }

        private async Task<ServiceDiscoveryClient> Connect(string name = "Caller", Action<ClientConfigurationOptions>? configure = null)
        {
            var options = new ClientConfigurationOptions
            {
                DiscoveryServerHost = "127.0.0.1",
                Port = _options.Port,
                ServiceName = name,
                ServiceAddress = "10.0.0.1",
                CallbackPort = 3,
                RequestTimeoutSeconds = 2
            };
            configure?.Invoke(options);
            var client = new ServiceDiscoveryClient(
                new RecordingLogger<ServiceDiscoveryClient>(), options, Mock.Of<IMulticastClient>(), []);
            _disposables.Insert(0, client);
            await client.Start();
            Assert.True(SpinWait.SpinUntil(() => client.State == States.Connected, TimeSpan.FromSeconds(20)));
            return client;
        }

        private Task Register(string name, params int[] ports) =>
            Task.WhenAll(ports.Select(port => _server.RegisterService(
                new ServiceDto { ServiceName = name, ServiceHost = "127.0.0.1", ServicePort = port, HealthState = EnumServiceHealth.Healthy }, null!)));

        private static async Task<int[]> Ports(ServiceDiscoveryClient client, string name, int calls = 6)
        {
            var ports = new SortedSet<int>();

            for (var i = 0; i < calls; i++)
                ports.Add((await client.GetService(name)).Service.ServicePort);

            return ports.ToArray();
        }

        private static async Task<ServiceDto> Find(ServiceDiscoveryClient client, string name, int port) =>
            (await client.FindService(name)).Services.Single(n => n.ServicePort == port);

        /// <summary>
        /// A port where somebody listens.
        /// </summary>
        private int OpenPort()
        {
            var listener = new TcpListener(IPAddress.Loopback, 0);
            listener.Start();
            _disposables.Add(listener);
            return ((IPEndPoint)listener.LocalEndpoint).Port;
        }

        /// <summary>
        /// A port where nobody listens.
        /// </summary>
        private static int ClosedPort()
        {
            using var listener = new TcpListener(IPAddress.Loopback, 0);
            listener.Start();
            return ((IPEndPoint)listener.LocalEndpoint).Port;
        }

        private static SocketException Refused() => new((int)SocketError.ConnectionRefused);

        [Fact]
        public async Task WhenAnInstanceFailsThenOnlyThisClientAvoidsIt()
        {
            await Register("Orders", 1, 2, 3);
            var caller = await Connect();
            var other = await Connect("Other");

            caller.ReportFailure(await Find(caller, "Orders", 2), "blocked");

            Assert.Equal(new[] { 1, 3 }, await Ports(caller, "orders"));
            Assert.Equal(new[] { 1, 2, 3 }, await Ports(other, "Orders"));
            Assert.Equal(2, (await caller.FindService("Orders")).Services.Last().ServicePort);
        }

        [Fact]
        public async Task WhenTheTimeIsOverThenItIsTriedAgainAndTheNextTimeIsLonger()
        {
            await Register("Orders", 1, 2);
            var caller = await Connect(configure: n => n.UnreachableSeconds = 1);
            var one = await Find(caller, "Orders", 1);

            caller.ReportFailure(one);
            Assert.Equal(new[] { 2 }, await Ports(caller, "Orders"));
            await Task.Delay(1200, TestContext.Current.CancellationToken);
            Assert.Equal(new[] { 1, 2 }, await Ports(caller, "Orders"));

            caller.ReportFailure(one);
            await Task.Delay(1200, TestContext.Current.CancellationToken);
            Assert.Equal(new[] { 2 }, await Ports(caller, "Orders"));

            caller.ReportSuccess(one);
            Assert.Equal(new[] { 1, 2 }, await Ports(caller, "Orders"));
        }

        [Fact]
        public async Task WhenAllFailThenOneIsReturnedWithAWarning()
        {
            await Register("Orders", 1);
            var caller = await Connect();
            Assert.False((await caller.GetService("Orders")).AllUnreachable);

            caller.ReportFailure(await Find(caller, "Orders", 1));
            var found = await caller.GetService("Orders");

            Assert.True(found.Ok);
            Assert.True(found.AllUnreachable);
        }

        [Fact]
        public async Task WhenThePrincipalFailsThenAPassiveInstanceIsNotUsed()
        {
            _options.LoadBalancingStrategy = LoadBalancingStrategy.Principal;
            await Register("Orders", 1);
            await Register("Orders", 2);
            var caller = await Connect();
            var principal = (await caller.GetService("Orders")).Service;

            caller.ReportFailure(principal);
            var found = await caller.GetService("Orders");

            Assert.True(found.AllUnreachable);
            Assert.Equal(principal.ServicePort, found.Service.ServicePort);
        }

        [Fact]
        public async Task WhenTheServerIsDownThenTheKnownInstancesThatFailAreAvoidedToo()
        {
            await Register("Orders", 1, 2);
            var caller = await Connect();
            caller.ReportFailure(await Find(caller, "Orders", 2));
            await _server.Stop();

            Assert.Equal(new[] { 1 }, await Ports(caller, "Orders", 3));
            Assert.True((await caller.GetService("Orders")).FromCache);
        }

        [Fact]
        public async Task TheServerKnowsWhoCannotConnect()
        {
            await Register("Orders", 1);
            var caller = await Connect();
            var one = await Find(caller, "Orders", 1);
            var patience = TimeSpan.FromSeconds(20);

            caller.ReportFailure(one, "blocked " + new string('x', 1000));

            Assert.True(SpinWait.SpinUntil(() => ConnectionProblem.Find(_server.ServiceDictionary.Values).Count == 1, patience));
            var problem = ConnectionProblem.Find(_server.ServiceDictionary.Values).Single();
            Assert.Equal("Caller", problem.Caller.ServiceName);
            Assert.Equal(1, problem.Target.Port);
            Assert.StartsWith("blocked", problem.Reason);

            caller.ReportSuccess(one);
            Assert.True(SpinWait.SpinUntil(() => ConnectionProblem.Find(_server.ServiceDictionary.Values).Count == 0, patience));
        }

        [Fact]
        public async Task WhenTestingConnectionsThenOnlyTheOnesThatWorkAreReturned()
        {
            var open = OpenPort();
            await Register("Orders", open, ClosedPort(), ClosedPort());
            var caller = await Connect(configure: n => n.TestConnection = true);

            Assert.Equal(new[] { open }, await Ports(caller, "Orders"));
        }

        [Fact]
        public async Task CallServiceTriesAnotherInstance()
        {
            var open = OpenPort();
            await Register("Orders", open, ClosedPort(), ClosedPort());
            var caller = await Connect();

            for (var i = 0; i < 3; i++)
            {
                var port = await caller.CallService("Orders", async service =>
                {
                    using var tcp = new TcpClient();
                    await tcp.ConnectAsync(service.ServiceHost, service.ServicePort);
                    return service.ServicePort;
                }, cancellationToken: TestContext.Current.CancellationToken);

                Assert.Equal(open, port);
            }
        }

        [Fact]
        public async Task CallServiceExplainsThatNothingWorks()
        {
            await Register("Orders", 1, 2);
            var caller = await Connect();
            var calls = 0;

            var error = await Assert.ThrowsAsync<ServiceUnreachableException>(() => caller.CallService<int>("Orders", _ =>
            {
                calls++;
                throw new HttpRequestException("failed", Refused());
            }, cancellationToken: TestContext.Current.CancellationToken));

            Assert.Equal(2, calls);
            Assert.Equal("Orders", error.ServiceName);
            Assert.Contains("127.0.0.1:1", error.Message);
            Assert.Contains("127.0.0.1:2", error.Message);
            Assert.IsType<HttpRequestException>(error.InnerException);

            await Assert.ThrowsAsync<ServiceUnreachableException>(
                () => caller.CallService("Missing", Task.FromResult, cancellationToken: TestContext.Current.CancellationToken));
        }

        [Fact]
        public async Task CallServiceDoesNotRepeatARequestThatMayHaveBeenAttended()
        {
            var open = OpenPort();
            var closed = ClosedPort();
            await Register("Orders", open);
            await Register("Closed", closed, 1);
            var caller = await Connect();
            var calls = 0;

            Task<int> Fail(Exception e)
            {
                calls++;
                return Task.FromException<int>(e);
            }

            await Assert.ThrowsAsync<InvalidOperationException>(() => caller.CallService(
                "Orders", _ => Fail(new InvalidOperationException()), cancellationToken: TestContext.Current.CancellationToken));
            await Assert.ThrowsAsync<TimeoutException>(() => caller.CallService(
                "Orders", _ => Fail(new TimeoutException()), cancellationToken: TestContext.Current.CancellationToken));
            Assert.Equal(2, calls);

            // It is a slow service, not an unreachable one.
            Assert.False((await caller.GetService("Orders")).AllUnreachable);

            // Here it is not possible to connect, so the next call uses the other.
            var failed = 0;
            await Assert.ThrowsAsync<TimeoutException>(() => caller.CallService("Closed", service =>
            {
                failed = service.ServicePort;
                return Fail(new TimeoutException());
            }, cancellationToken: TestContext.Current.CancellationToken));
            Assert.Equal(3, calls);
            Assert.DoesNotContain(failed, await Ports(caller, "Closed"));
        }

        [Fact]
        public async Task WhenCancelledThenTheInstanceIsNotToBlame()
        {
            await Register("Orders", ClosedPort());
            var caller = await Connect();
            using var cancel = new CancellationTokenSource();

            await Assert.ThrowsAsync<OperationCanceledException>(() => caller.CallService<int>("Orders", _ =>
            {
                cancel.Cancel();
                throw new OperationCanceledException(cancel.Token);
            }, cancellationToken: cancel.Token));

            Assert.False((await caller.GetService("Orders")).AllUnreachable);
        }

        /// <summary>
        /// Calls a service with only one instance, and returns the error.
        /// </summary>
        private static async Task<Exception> ErrorOf(ServiceDiscoveryClient caller, Func<ServiceDto, Task<int>> call) =>
            (await Record.ExceptionAsync(() => caller.CallService("Orders", call, cancellationToken: TestContext.Current.CancellationToken)))!;

        [Fact]
        public async Task TheErrorsOfRealGrpcAndHttpCallsAreUnderstood()
        {
            await Register("Orders", ClosedPort());
            var caller = await Connect();
            using var http = new HttpClient();

            var grpc = await ErrorOf(caller, async service =>
            {
                using var channel = GrpcChannel.ForAddress($"http://{service.ServiceHost}:{service.ServicePort}");
                var client = new DiscoveryService.DiscoveryServiceClient(channel);
                await client.FindServiceAsync(new FindServiceRequest(), cancellationToken: TestContext.Current.CancellationToken);
                return 1;
            });
            var web = await ErrorOf(caller, async service =>
            {
                await http.GetAsync($"http://{service.ServiceHost}:{service.ServicePort}", TestContext.Current.CancellationToken);
                return 1;
            });

            Assert.IsType<RpcException>(Assert.IsType<ServiceUnreachableException>(grpc).InnerException);
            Assert.IsType<HttpRequestException>(Assert.IsType<ServiceUnreachableException>(web).InnerException);
        }

        [Fact]
        public async Task LostConnectionsAreNotConnectionFailures()
        {
            await Register("Orders", OpenPort());
            var caller = await Connect();

            Task<Exception> Throw(Exception e) => ErrorOf(caller, _ => Task.FromException<int>(e));

            Assert.IsType<HttpRequestException>(await Throw(new HttpRequestException("x", new SocketException((int)SocketError.ConnectionReset))));
            Assert.IsType<RpcException>(await Throw(new RpcException(new Status(StatusCode.Unavailable, "Socket closed"))));
            Assert.IsType<ServiceUnreachableException>(
                await Throw(new RpcException(new Status(StatusCode.Unavailable, "failed to connect to all addresses"))));
        }

        public void Dispose() => _disposables.ForEach(n => n.Dispose());
    }
}
