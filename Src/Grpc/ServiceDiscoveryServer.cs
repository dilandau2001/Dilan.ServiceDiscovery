using Grpc.Core;
using Microsoft.Extensions.Logging;
using System;
using System.Collections.Concurrent;
using System.Linq;
using System.Threading.Tasks;
using System.Timers;

namespace Dilan.GrpcServiceDiscovery.Grpc
{
    /// <summary>
    /// Discovery server: keeps the list of registered services and answers the gRPC calls.
    /// It can host itself with Start(), or be hosted by another gRPC server such as ASP.NET Core.
    /// </summary>
    public sealed class ServiceDiscoveryServer : DiscoveryService.DiscoveryServiceBase, IDisposable
    {
        /// <summary>
        /// Registry of services.
        /// </summary>
        private readonly IServerManagerLogic _logic;

        /// <summary>
        /// Self hosted Grpc.Core server, null when not started.
        /// </summary>
        private Server _server;

        /// <summary>
        /// Announces the server for auto discovery.
        /// </summary>
        private readonly IMulticastClient _client;

        /// <summary>
        /// Schedules the auto discovery announcements.
        /// </summary>
        private readonly Timer _tempo;

        /// <summary>
        /// Chooses the instance returned by GetService.
        /// </summary>
        private readonly ILoadBalancer _balancer;

        /// <summary>
        /// Initialize a new instance of the ServiceDiscoveryServer class.
        /// </summary>
        /// <param name="logger">Logger.</param>
        /// <param name="logic">Registry of services.</param>
        /// <param name="options">Server configuration.</param>
        /// <param name="client">Multicast client used to announce the server.</param>
        public ServiceDiscoveryServer(
            ILogger<ServiceDiscoveryServer> logger,
            IServerManagerLogic logic,
            ServiceConfigurationOptions options,
            IMulticastClient client)
            : this(logger, logic, options, client, new LoadBalancer())
        {
        }

        /// <summary>
        /// Initialize a new instance of the ServiceDiscoveryServer class with a custom load balancer.
        /// </summary>
        /// <param name="logger">Logger.</param>
        /// <param name="logic">Registry of services.</param>
        /// <param name="options">Server configuration.</param>
        /// <param name="client">Multicast client used to announce the server.</param>
        /// <param name="balancer">Chooses the instance returned by GetService.</param>
        public ServiceDiscoveryServer(
            ILogger<ServiceDiscoveryServer> logger,
            IServerManagerLogic logic,
            ServiceConfigurationOptions options,
            IMulticastClient client,
            ILoadBalancer balancer)
        {
            Logger = logger;
            _balancer = balancer ?? new LoadBalancer();
            Logger.BeginScope(nameof(ServiceDiscoveryServer));
            Options = options;
            _logic = logic;
            _client = client;
            _tempo = new Timer(TimeSpan.FromSeconds(options.AutoDiscoverFreq).TotalMilliseconds);
            _tempo.Elapsed += TempoOnElapsed;
            _logic.ServiceModelListChanged += LogicOnServiceModelListChanged;
        }

        /// <summary>
        /// Event that occurs when any part of the current list has changed.
        /// </summary>
        public event EventHandler ServiceModelListChanged;
        
        /// <summary>
        /// Gets or sets the list of available services.
        /// </summary>
        public ConcurrentDictionary<string, ServiceModel> ServiceDictionary => _logic.ServiceDictionary;

        /// <summary>
        /// Gets or sets the Logger.
        /// <remarks>I hardly tried to make this be auto injected by auto-fixture with no success.</remarks>
        /// </summary>
        public ILogger<ServiceDiscoveryServer> Logger { get; set; }

        /// <summary>
        /// Server configuration.
        /// </summary>
        public ServiceConfigurationOptions Options { get; set; }

        /// <summary>
        /// Hosts the gRPC service on Options.Port and starts auto discovery if enabled.
        /// Throws if a secure connection is configured and the certificate cannot be used.
        /// </summary>
        public void Start()
        {
            using (Logger.BeginScope(nameof(Start)))
            {
                if (_server != null)
                {
                    Logger.LogTrace("Service is already started and you need to stop if first.");
                    return;
                }

                var port = Options.Port;
                ServerCredentials credentials = ServerCredentials.Insecure;

                // A missing or unusable certificate throws: we never fall back to an insecure port.
                if (Options.UseSecureConnection)
                {
                    Logger.LogTrace("Search for certificate");
                    var cert = CertificateExporter.LoadServerCertificate(Options);
                    Logger.LogInformation($"Using certificate {cert.Subject} ({cert.Thumbprint})");
                    credentials = CertificateExporter.CreateSslServerCredentials(cert);
                }
                else
                {
                    Logger.LogTrace("Using insecure");
                }

                if (!string.IsNullOrEmpty(Options.ApiKey) && !Options.UseSecureConnection)
                {
                    Logger.LogWarning("ApiKey is configured without UseSecureConnection: the key travels in clear text.");
                }

                _server = new Server();
                _server.Services.Add(DiscoveryService.BindService(this));
                _server.Ports.Add(new ServerPort("0.0.0.0", port, credentials));

                Logger.LogTrace("Starting service in port " + port);
                _server.Start();

                StartAutoDiscovery();
            }
        }

        /// <summary>
        /// Starts announcing the server on the network, if EnableAutoDiscover is set. Start() already does it:
        /// call it only when the gRPC service is hosted by something else, such as ASP.NET Core.
        /// The announced port is Options.Port.
        /// </summary>
        public void StartAutoDiscovery()
        {
            if (!Options.EnableAutoDiscover)
                return;

            Logger.LogTrace("Auto discover is enabled");
            _client.JoinMulticastGroup(Options.AutoDiscoverMulticastGroup, Options.AutoDiscoverPort);
            _tempo.Interval = TimeSpan.FromSeconds(Options.AutoDiscoverFreq).TotalMilliseconds;
            _tempo.Start();
        }

        /// <summary>
        /// Shuts down the announcements and the self hosted server, if any.
        /// </summary>
        public async Task Stop()
        {
            using (Logger.BeginScope(nameof(Stop)))
            {
                _tempo.Stop();

                if (_server == null)
                    return;

                await _server.ShutdownAsync();
                _server = null;
            }
        }

        #region Overrides of DiscoveryServiceBase

        /// <summary>
        /// Call to register a service.
        /// This must be called by server clients on start and repeatedly during operation.
        /// </summary>
        /// <param name="request">The request received from the client.</param>
        /// <param name="context">The context of the server-side call handler being invoked.</param>
        /// <returns>The response to send back to the client (wrapped by a task).</returns>
        public override Task<RegisterServiceResponse> RegisterService(ServiceDto request, ServerCallContext context)
        {
            CheckApiKey(context);

            using (Logger.BeginScope(nameof(RegisterService) + $"({request})"))
            {
                var response = new RegisterServiceResponse
                {
                    Ok = true,
                    RefreshRateSeconds = Options.RefreshTimeInSeconds
                };

                try
                {
                    var model = _logic.AddOrUpdate(request);
                    response.ServiceId = model.Id;
                    response.Principal = model.Principal;
                }
                catch (Exception e)
                {
                    response.Ok = false;
                    response.Error = e.Message;
                }

                Logger.LogDebug("Result is " + response);
                return Task.FromResult(response);  
            }
        }

        /// <summary>
        /// Call service to retrieve all services with service name.
        /// </summary>
        /// <param name="request">The request received from the client.</param>
        /// <param name="context">The context of the server-side call handler being invoked.</param>
        /// <returns>The response to send back to the client (wrapped by a task).</returns>
        public override Task<FindServiceResponse> FindService(FindServiceRequest request, ServerCallContext context)
        {
            CheckApiKey(context);

            using (Logger.BeginScope(nameof(FindService) + $"({request})"))
            {
                var response = new FindServiceResponse
                {
                    Ok = true
                };

                try
                {
                    var items = _logic.FindService(request.Name, request.Scope);
                    items.ForEach(n=>response.Services.Add(n.ToServiceDto()));
                }
                catch (Exception e)
                {
                    response.Ok = false;
                    response.Error = e.Message;
                }

                Logger.LogDebug("Result is " + response);
                return Task.FromResult(response); 
            }
        }

        /// <summary>
        /// Call service to retrieve one instance, chosen by the configured load balancing strategy.
        /// It runs on every request of the callers, so it avoids scopes and log formatting.
        /// </summary>
        /// <param name="request">The request received from the client.</param>
        /// <param name="context">The context of the server-side call handler being invoked.</param>
        /// <returns>The response to send back to the client (wrapped by a task).</returns>
        public override Task<GetServiceResponse> GetService(GetServiceRequest request, ServerCallContext context)
        {
            CheckApiKey(context);

            var name = request.Name ?? string.Empty;
            var scope = request.Scope ?? string.Empty;
            var strategy = Options.GetLoadBalancingStrategy(name);
            var response = new GetServiceResponse { Strategy = strategy.ToString() };

            try
            {
                var key = request.Key;

                if (string.IsNullOrEmpty(key) && strategy == LoadBalancingStrategy.ConsistentHash)
                {
                    key = StaticHelpers.GetPeerHost(context?.Peer);
                }

                var candidates = _logic.FindService(name, scope);
                var chosen = _balancer.Select(candidates, strategy, name.ToLowerInvariant() + "|" + scope.ToLowerInvariant(), key);

                if (chosen == null)
                {
                    response.Error = $"There is no enabled and healthy instance of '{name}'" +
                                     (scope.Length > 0 ? $" in scope '{scope}'." : ".");
                }
                else
                {
                    response.Ok = true;
                    response.Service = chosen.ToServiceDto();
                }
            }
            catch (Exception e)
            {
                response.Ok = false;
                response.Error = e.Message;
            }

            if (Logger.IsEnabled(LogLevel.Debug))
            {
                Logger.LogDebug("GetService result is " + response);
            }

            return Task.FromResult(response);
        }

        #endregion

        #region Private

        /// <summary>
        /// Rejects the call when an ApiKey is configured and the client does not send it.
        /// </summary>
        private void CheckApiKey(ServerCallContext context)
        {
            if (string.IsNullOrEmpty(Options.ApiKey))
                return;

            var received = context?.RequestHeaders
                .FirstOrDefault(n => n.Key == StaticHelpers.ApiKeyHeader)?.Value;

            if (!FixedTimeEquals(received, Options.ApiKey))
            {
                throw new RpcException(new Status(StatusCode.Unauthenticated, "Invalid or missing api key."));
            }
        }

        /// <summary>
        /// Compares the keys without revealing through timing how much of them matches.
        /// </summary>
        private static bool FixedTimeEquals(string received, string expected)
        {
            if (received == null)
                return false;

            var difference = received.Length ^ expected.Length;

            for (var i = 0; i < received.Length; i++)
            {
                difference |= received[i] ^ expected[i % expected.Length];
            }

            return difference == 0;
        }

        /// <summary>
        /// Sends one auto discovery announcement.
        /// </summary>
        private void TempoOnElapsed(object sender, ElapsedEventArgs e)
        {
            string mainIp = StaticHelpers.GetLocalIpAddress();
            Logger.LogTrace($"Ip found is {mainIp}");

            string sms = $"DiscoveryServerIp={mainIp};Port={Options.Port}";
            _client.Send(sms, Options.AutoDiscoverPort);
        }

        /// <summary>
        /// Forwards the registry changes.
        /// </summary>
        private void LogicOnServiceModelListChanged(object sender, EventArgs e)
        {
            ServiceModelListChanged?.Invoke(this, EventArgs.Empty);
        }

        #endregion

        #region IDisposable

        /// <summary>Performs application-defined tasks associated with freeing, releasing, or resetting unmanaged resources.</summary>
        public void Dispose()
        {
            Stop().Wait();
            _tempo.Elapsed -= TempoOnElapsed;
            _tempo.Dispose();
            _logic?.Dispose();
        }

        #endregion
    }
}
