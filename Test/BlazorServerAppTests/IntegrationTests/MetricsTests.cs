using System.Collections.Concurrent;
using System.Diagnostics.Metrics;

namespace BlazorServerAppTests.IntegrationTests
{
    /// <summary>
    /// The meters are shared by the process and other tests run at the same time, so each test uses its own service name.
    /// </summary>
    public sealed class MetricsTests : IDisposable
    {
        private readonly string _service = "metrics-" + Guid.NewGuid().ToString("N");
        private readonly ConcurrentQueue<(string Name, double Value, Dictionary<string, object?> Tags)> _measurements = new();
        private readonly MeterListener _listener = new();
        private readonly ServiceConfigurationOptions _options = new()
        {
            EnableAutoDiscover = false,
            UseSecureConnection = false,
            TimeOutCheckingTimeMs = 60000
        };
        private readonly ServerManagerLogic _logic;
        private readonly ServiceDiscoveryServer _server;

        public MetricsTests()
        {
            _listener.InstrumentPublished = (instrument, listener) =>
            {
                if (instrument.Meter.Name == DiscoveryMetrics.MeterName)
                    listener.EnableMeasurementEvents(instrument);
            };
            _listener.SetMeasurementEventCallback<long>((i, value, tags, _) => Add(i, value, tags));
            _listener.SetMeasurementEventCallback<int>((i, value, tags, _) => Add(i, value, tags));
            _listener.SetMeasurementEventCallback<double>((i, value, tags, _) => Add(i, value, tags));
            _listener.Start();

            _logic = new ServerManagerLogic(_options);
            _server = new ServiceDiscoveryServer(
                Mock.Of<ILogger<ServiceDiscoveryServer>>(), _logic, _options, Mock.Of<IMulticastClient>());
        }

        private void Add(Instrument instrument, double value, ReadOnlySpan<KeyValuePair<string, object?>> tags) =>
            _measurements.Enqueue((instrument.Name, value, tags.ToArray().ToDictionary(n => n.Key, n => n.Value)));

        /// <summary>
        /// Sum of the measurements with these tags.
        /// </summary>
        private double Sum(string name, params (string Key, string Value)[] tags) =>
            _measurements.Where(n => n.Name == name && tags.All(t => Equals(n.Tags.GetValueOrDefault(t.Key), t.Value))).Sum(n => n.Value);

        private double Instances(string state)
        {
            _measurements.Clear();
            _listener.RecordObservableInstruments();
            return Sum(DiscoveryMetrics.ServerInstances, ("service", _service), ("state", state));
        }

        private Task Register(int port, EnumServiceHealth health = EnumServiceHealth.Healthy) =>
            _server.RegisterService(
                new ServiceDto { ServiceName = _service, ServiceHost = "host", ServicePort = port, HealthState = health }, null!);

        [Fact]
        public async Task CallersThatCannotConnectAreCounted()
        {
            await Register(1);

            for (var i = 1; i <= 2; i++)
            {
                var caller = new ServiceDto { ServiceName = "caller", ServiceHost = "host", ServicePort = i, HealthState = EnumServiceHealth.Healthy };
                caller.Unreachable.Add(new UnreachableReport { ServiceName = _service, ServiceHost = "host", ServicePort = 1 });
                caller.Unreachable.Add(new UnreachableReport { ServiceName = _service, ServiceHost = "unknown", ServicePort = 1 });
                await _server.RegisterService(caller, null!);
            }

            _measurements.Clear();
            _listener.RecordObservableInstruments();

            Assert.Equal(2, Sum(DiscoveryMetrics.ServerConnectionProblems, ("service", _service), ("caller", "caller"), ("address", "host:1")));
            Assert.Equal(2, Sum(DiscoveryMetrics.ServerConnectionProblems, ("service", _service)));
        }

        [Fact]
        public async Task InstancesAreCountedByState()
        {
            await Register(1);
            await Register(2);
            await Register(3, EnumServiceHealth.Unhealthy);
            await Register(4, EnumServiceHealth.Starting);
            _server.ServiceDictionary.Values.Single(n => n.Port == 2).Enabled = false;

            Assert.Equal(1, Instances("available"));
            Assert.Equal(1, Instances("disabled"));
            Assert.Equal(1, Instances("unhealthy"));
            Assert.Equal(1, Instances("starting"));
            Assert.Equal(0, Instances("offline"));

            // Zero is reported too, so an alert can compare with it.
            Assert.Contains(_measurements, n => Equals(n.Tags.GetValueOrDefault("service"), _service) && Equals(n.Tags["state"], "offline"));
        }

        [Fact]
        public async Task AnInstanceThatStopsRegisteringExpiresOnce()
        {
            await Register(1);
            _server.ServiceDictionary.Values.Single().TimeoutTime = DateTimeOffset.Now.AddSeconds(-1);

            _logic.ForceRefresh();
            _logic.ForceRefresh();

            Assert.Equal(1, Sum(DiscoveryMetrics.ServerExpirations, ("service", _service)));
            Assert.Equal(1, Instances("offline"));
        }

        [Fact]
        public async Task SearchesAndAssignmentsAreCounted()
        {
            await Register(1);
            await _server.GetService(new GetServiceRequest { Name = _service.ToUpperInvariant() }, null!);
            await _server.GetService(new GetServiceRequest { Name = _service }, null!);
            await _server.FindService(new FindServiceRequest { Name = _service }, null!);
            _server.ServiceDictionary.Values.Single().TimeoutTime = DateTimeOffset.Now.AddSeconds(-1);
            _logic.ForceRefresh();
            await _server.GetService(new GetServiceRequest { Name = _service }, null!);

            Assert.Equal(1, Sum(DiscoveryMetrics.ServerRegistrations, ("service", _service), ("result", "ok")));
            Assert.Equal(2, Sum(DiscoveryMetrics.ServerAssignments, ("service", _service), ("address", "host:1"), ("strategy", "RoundRobin")));
            Assert.Equal(2, Sum(DiscoveryMetrics.ServerLookups, ("service", _service), ("method", "GetService"), ("result", "ok")));
            Assert.Equal(1, Sum(DiscoveryMetrics.ServerLookups, ("service", _service), ("method", "FindService"), ("result", "ok")));
            Assert.Equal(1, Sum(DiscoveryMetrics.ServerLookups, ("service", _service), ("method", "GetService"), ("result", "no_instance")));
            Assert.True(Sum(DiscoveryMetrics.ServerLookupDuration, ("method", "GetService")) > 0);
        }

        [Fact]
        public async Task NamesThatNobodyRegisteredDoNotCreateSeries()
        {
            await _server.GetService(new GetServiceRequest { Name = _service }, null!);

            Assert.DoesNotContain(_measurements, n => n.Tags.Values.Contains(_service));
            Assert.True(Sum(DiscoveryMetrics.ServerLookups, ("service", "(unknown)"), ("result", "no_instance")) >= 1);
        }

        [Fact]
        public async Task ClientReportsItsConnectionAndItsRejections()
        {
            _options.Port = 6431;
            _options.ApiKey = "right";
            _server.Start();

            var options = new ClientConfigurationOptions
            {
                DiscoveryServerHost = "localhost",
                Port = _options.Port,
                UseSecureConnection = false,
                ServiceName = _service,
                ApiKey = "wrong"
            };
            using var client = new ServiceDiscoveryClient(
                Mock.Of<ILogger<ServiceDiscoveryClient>>(), options, Mock.Of<IMulticastClient>(), new List<IMetadataProvider>());

            await client.Start();
            Assert.Equal(1, Sum(DiscoveryMetrics.ClientRegistrations, ("service", _service), ("result", "rejected")));
            Assert.True(Sum(DiscoveryMetrics.ServerRejectedCalls, ("method", "RegisterService")) >= 1);
            _listener.RecordObservableInstruments();
            Assert.Equal(0, Sum(DiscoveryMetrics.ClientConnected, ("service", _service)));

            // The client tries again after 5 seconds.
            options.ApiKey = "right";
            Assert.True(SpinWait.SpinUntil(() => client.State == ServiceDiscoveryClient.States.Connected, TimeSpan.FromSeconds(15)));
            await client.GetService(_service);

            _listener.RecordObservableInstruments();
            Assert.Equal(1, Sum(DiscoveryMetrics.ClientConnected, ("service", _service)));
            Assert.Equal(1, Sum(DiscoveryMetrics.ClientConnections, ("service", _service)));
            Assert.True(Sum(DiscoveryMetrics.ClientLookupDuration, ("method", "GetService"), ("result", "ok")) > 0);
        }

        public void Dispose()
        {
            _server.Dispose();
            _listener.Dispose();
        }
    }
}
