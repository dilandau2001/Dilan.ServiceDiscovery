using Appccelerate.StateMachine;
using Appccelerate.StateMachine.AsyncMachine;
using Appccelerate.StateMachine.AsyncMachine.Events;
using Grpc.Core;
using Grpc.Net.Client;
using Microsoft.Extensions.Logging;
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.Net.Http;
using System.Net.Security;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using System.Timers;
using Timer = System.Timers.Timer;

namespace Dilan.GrpcServiceDiscovery.Grpc
{
    /// <summary>
    /// Instance of the client that tries to connect to the server and registers periodically.
    /// </summary>
    public sealed class ServiceDiscoveryClient : IDisposable
    {
        /// <summary>
        /// Generated gRPC client bound to the current channel.
        /// </summary>
        private DiscoveryService.DiscoveryServiceClient _client;

        /// <summary>
        /// Drives the connection life cycle, see BuildGraph.
        /// </summary>
        private AsyncPassiveStateMachine<States, Events> _machine;

        /// <summary>
        /// Schedules the next registration or discovery retry.
        /// </summary>
        private readonly Timer _tempo;

        /// <summary>
        /// Backing field of State.
        /// </summary>
        private States _currentState;

        /// <summary>
        /// Seconds until the next registration, decided by the server.
        /// </summary>
        private int _refreshTime;

        /// <summary>
        /// Receives the server announcements for auto discovery.
        /// </summary>
        private readonly IMulticastClient _multicastClient;

        /// <summary>
        /// Sources of the metadata sent on each registration.
        /// </summary>
        private readonly IEnumerable<IMetadataProvider> _metadataProviders;

        /// <summary>
        /// Server address learnt by auto discovery.
        /// </summary>
        private string _discoveryServerHost;

        /// <summary>
        /// Server port learnt by auto discovery.
        /// </summary>
        private int _discoveryServerPort;

        /// <summary>
        /// True while the auto discovered address must be used.
        /// </summary>
        private bool _discoveryFound;

        /// <summary>
        /// Current channel: GrpcChannel, or Grpc.Core Channel on .NET Framework.
        /// </summary>
        private ChannelBase _channel;

        /// <summary>
        /// Server the next registration will be sent to.
        /// </summary>
        private string _targetHost;

        /// <summary>
        /// Port the next registration will be sent to.
        /// </summary>
        private int _targetPort;

        /// <summary>
        /// True when running on the full .NET Framework.
        /// </summary>
        private static readonly bool IsNetFramework =
            RuntimeInformation.FrameworkDescription.StartsWith(".NET Framework", StringComparison.Ordinal);

        /// <summary>
        /// Address of the current channel, null forces creating a new one.
        /// </summary>
        private string _channelAddress;

        /// <summary>
        /// True when the last registration call was rejected because of the api key.
        /// </summary>
        private bool _rejectedByServer;

        /// <summary>
        /// Requests in progress, counted by TrackRequest.
        /// </summary>
        private int _activeRequests;

        /// <summary>
        /// Average response time in milliseconds, NaN until the first tracked request ends.
        /// </summary>
        private double _responseTimeMs = double.NaN;

        /// <summary>
        /// True once TrackRequest has been used, so the load is reported.
        /// </summary>
        private bool _tracking;

        /// <summary>
        /// Protects the response time average.
        /// </summary>
        private readonly object _loadSync = new object();

        /// <summary>
        /// Possible client states
        /// </summary>
        public enum States
        {
            /// <summary>
            /// Initial, not started, not connected state.
            /// </summary>
            NotConnected,

            /// <summary>
            /// Auto discovering state. The client is waiting for multicast message in the configured group and port.
            /// </summary>
            AutoDiscovering,

            /// <summary>
            /// Connecting state. The client already knows where a server is and is trying to register in it.
            /// </summary>
            Connecting,

            /// <summary>
            /// Connected. The client was able to reach the server and it is already registered.
            /// </summary>
            Connected
        }

        /// <summary>
        /// Events that move the state machine.
        /// </summary>
        private enum Events
        {
            ConnectionRequested,
            DisconnectionRequested,
            ConnectSuccessFull,
            ConnectionFailed,
            TimerFired,
            AutoDiscoveringNeeded,
            AutoDiscoveringFinished
        }

        /// <summary>
        /// Creates a client that registers a service in the discovery server.
        /// </summary>
        /// <param name="logger">Logger.</param>
        /// <param name="options">Client configuration.</param>
        /// <param name="multicastClient">Used for auto discovery when no server host is configured.</param>
        /// <param name="metadataProviders">Sources of extra information sent with each registration.</param>
        public ServiceDiscoveryClient(
            ILogger<ServiceDiscoveryClient> logger,
            ClientConfigurationOptions options,
            IMulticastClient multicastClient,
            IEnumerable<IMetadataProvider> metadataProviders)
        {
            Logger = logger;
            Logger.BeginScope(nameof(ServiceDiscoveryClient));
            Options = options;
            _currentState = States.NotConnected;
            _multicastClient = multicastClient;
            _metadataProviders = metadataProviders;
            
            _tempo = new Timer(1000);
            _tempo.Elapsed += TempoOnElapsed;
            
            BuildGraph();

            _multicastClient.DataReceived += MulticastClientOnDataReceived;
            _machine.TransitionExceptionThrown += MachineOnTransitionExceptionThrown;
        }


        /// <summary>
        /// Gets or sets the Logger.
        /// <remarks>I hardly tried to make this be auto injected by auto fixture with no success.</remarks>
        /// </summary>
        public ILogger<ServiceDiscoveryClient> Logger { get; set; }

        /// <summary>
        /// Gets or sets the client configuration options.
        /// </summary>
        public ClientConfigurationOptions Options { get; set; }

        /// <summary>
        /// Gets the current state.
        /// </summary>
        public States State
        {
            get => _currentState;
            private set
            {
                if (_currentState != value)
                {
                    _currentState = value; 
                    Logger.LogTrace($"State changed to {value}");
                }
            }
        }

        /// <summary>
        /// Gets or sets the service health.
        /// </summary>
        public EnumServiceHealth ServiceHealth { get; set; } = EnumServiceHealth.Healthy;

        /// <summary>
        /// Client metadata.
        /// </summary>
        public Dictionary<string, string> ExtraData { get; } = new Dictionary<string, string>();

        /// <summary>
        /// Requests in progress, counted by <see cref="TrackRequest"/>.
        /// </summary>
        public int ActiveRequests => Volatile.Read(ref _activeRequests);

        /// <summary>
        /// Recent average response time in milliseconds of the requests counted by <see cref="TrackRequest"/>,
        /// NaN until the first one ends.
        /// </summary>
        public double ResponseTimeMs
        {
            get
            {
                lock (_loadSync)
                {
                    return _responseTimeMs;
                }
            }
        }

        /// <summary>
        /// Counts a request this service is attending, until the returned object is disposed.
        /// The requests in progress and the response time are sent on each registration, so the
        /// least connections and least response time strategies can use them.
        /// </summary>
        /// <example>
        /// using (client.TrackRequest())
        /// {
        ///     // attend the request
        /// }
        /// </example>
        /// <returns>Disposing it ends the request. It can be disposed more than once.</returns>
        public IDisposable TrackRequest()
        {
            _tracking = true;
            Interlocked.Increment(ref _activeRequests);
            return new RequestTracker(this);
        }

        /// <summary>
        /// Ends a tracked request and adds its duration to the average.
        /// </summary>
        private void EndRequest(long startTimestamp)
        {
            Interlocked.Decrement(ref _activeRequests);
            var milliseconds = (Stopwatch.GetTimestamp() - startTimestamp) * 1000.0 / Stopwatch.Frequency;

            lock (_loadSync)
            {
                // Exponential moving average: recent requests weigh more and one slow request does not dominate.
                _responseTimeMs = double.IsNaN(_responseTimeMs) ? milliseconds : _responseTimeMs * 0.8 + milliseconds * 0.2;
            }
        }

        /// <summary>
        /// Starts the client.
        /// </summary>
        public async Task Start()
        {
            using (Logger.BeginScope(nameof(Start)))
            {
                if (_machine.IsRunning)
                    return;

                await _machine.Start();

                if (_machine != null)
                {
                    await _machine.Fire(Events.ConnectionRequested);
                }
            }
        }

        /// <summary>
        /// Stops the client.
        /// </summary>
        public async Task Stop()
        {
            using (Logger.BeginScope(nameof(Stop)))
            {
                if (_machine== null || !_machine.IsRunning)
                    return;

                await _machine.Fire(Events.DisconnectionRequested);
                await _machine.Stop();
            }
        }

        /// <summary>
        /// Actively registers the service.
        /// </summary>
        /// <param name="dto">Registers the client into the server.</param>
        public async Task<RegisterServiceResponse> RegisterService(ServiceDto dto)
        {
            using (Logger.BeginScope(nameof(RegisterService) + $"({dto})"))
            {
                RegisterServiceResponse result;

                _rejectedByServer = false;

                try
                {
                    result = await _client.RegisterServiceAsync(dto, CreateHeaders());
                }
                catch (Exception e)
                {
                    if (e is RpcException rpc && rpc.StatusCode == StatusCode.Unauthenticated)
                    {
                        _rejectedByServer = true;
                        Logger.LogError("The discovery server rejected the api key.");
                    }

                    result = new RegisterServiceResponse
                    {
                        Error = e.Message
                    };
                }

                Logger.LogDebug("Result is " + result);
                return result;
            }
        }

        /// <summary>
        /// Find all services that matches the service name and the scope.
        /// </summary>
        /// <param name="serviceName">Service name or tag.</param>
        /// <param name="scope">Scope of the request. If set it means that we are requesting all services from those belonging to a specific scope.</param>
        public async Task<FindServiceResponse> FindService(string serviceName, string scope = "")
        {
            using (Logger.BeginScope(nameof(FindService) + $"({serviceName}, {scope})"))
            {
                FindServiceResponse result;
                try
                {
                    result = await _client.FindServiceAsync(
                        new FindServiceRequest { Name = serviceName ?? string.Empty, Scope = scope ?? string.Empty },
                        CreateHeaders());
                }
                catch (Exception e)
                {
                    result = new FindServiceResponse
                    {
                        Error = e.Message
                    };
                }

                Logger.LogDebug("Result is " + result);
                return result;
            }
        }

        /// <summary>
        /// Asks the server for one instance of a service, chosen by its load balancing strategy.
        /// Call it before each request, or keep the instance for a short time.
        /// </summary>
        /// <param name="serviceName">Service name.</param>
        /// <param name="scope">If set, only instances of this scope.</param>
        /// <param name="key">Affinity key for the consistent hash strategy, such as a user or session id.
        /// If empty the server uses the address of this caller.</param>
        /// <returns>Ok and the instance, or the error. Servers older than 1.1 answer with an error.</returns>
        public async Task<GetServiceResponse> GetService(string serviceName, string scope = "", string key = "")
        {
            GetServiceResponse result;

            try
            {
                result = await _client.GetServiceAsync(
                    new GetServiceRequest { Name = serviceName ?? string.Empty, Scope = scope ?? string.Empty, Key = key ?? string.Empty },
                    CreateHeaders());
            }
            catch (Exception e)
            {
                result = new GetServiceResponse
                {
                    Error = e is RpcException rpc && rpc.StatusCode == StatusCode.Unimplemented
                        ? "The discovery server does not support GetService, update it."
                        : e.Message
                };
            }

            if (Logger.IsEnabled(LogLevel.Debug))
            {
                Logger.LogDebug("GetService result is " + result);
            }

            return result;
        }

        /// <summary>
        /// Timer elapsed
        /// </summary>
        private void TempoOnElapsed(object sender, ElapsedEventArgs e)
        {
            using (Logger.BeginScope(nameof(TempoOnElapsed)))
            {
                _machine.Fire(Events.TimerFired);
            }
        }

        /// <summary>
        /// Calculate all info that is going to be registered into the server.
        /// </summary>
        /// <returns>Returns the service information to be sent.</returns>
        private ServiceDto CalculateServiceDto()
        {
            var dto = new ServiceDto
            {
                HealthState = ServiceHealth,
                ServicePort = Options.CallbackPort,
                ServiceName = Options.ServiceName ?? string.Empty,
                ServiceHost = Options.ServiceAddress ?? string.Empty,
                Scope = Options.Scope ?? string.Empty
            };
            
            dto.Metadata.Add(ExtraData);

            // Add data from metadata providers
            if (_metadataProviders != null)
            {
                foreach (var metadataProvider in _metadataProviders)
                {
                    var data = metadataProvider.GetMetadata();
                    dto.Metadata.Add(data);
                }
            }

            dto.Metadata[LoadMetadataKeys.Weight] =
                Math.Min(LoadMetadataKeys.MaxWeight, Math.Max(1, Options.Weight)).ToString(CultureInfo.InvariantCulture);

            if (_tracking)
            {
                dto.Metadata[LoadMetadataKeys.ActiveRequests] = ActiveRequests.ToString(CultureInfo.InvariantCulture);
                var responseTime = ResponseTimeMs;

                if (!double.IsNaN(responseTime))
                {
                    dto.Metadata[LoadMetadataKeys.ResponseTimeMs] = responseTime.ToString("0.###", CultureInfo.InvariantCulture);
                }
            }
            
            return dto;
        }

        /// <summary>
        /// State machine.
        /// </summary>
        private void BuildGraph()
        {
            using (Logger.BeginScope(nameof(BuildGraph)))
            {
                var builder = new StateMachineDefinitionBuilder<States, Events>();

                builder.In(States.NotConnected)
                    .ExecuteOnEntry(NotConnectedOnEnter)
                    .On(Events.ConnectionRequested).Goto(States.Connecting);

                builder.In(States.Connecting)
                    .ExecuteOnEntry(ConnectingOnEnter)
                    .On(Events.AutoDiscoveringNeeded).Goto(States.AutoDiscovering)
                    .On(Events.DisconnectionRequested).Goto(States.NotConnected)
                    .On(Events.TimerFired).Execute(ExecuteRegistration)
                    .On(Events.ConnectSuccessFull).Goto(States.Connected);

                builder.In(States.AutoDiscovering)
                    .ExecuteOnEntry(AutoDiscoveringOnEnter)
                    .ExecuteOnExit(AutoDiscoveringOnExit)
                    .On(Events.AutoDiscoveringFinished).Goto(States.Connecting)
                    .On(Events.TimerFired).Execute(StartListening)
                    .On(Events.DisconnectionRequested).Goto(States.NotConnected);

                builder.In(States.Connected)
                    .ExecuteOnEntry(ConnectedOnEnter)
                    .ExecuteOnExit(ConnectedOnExit)
                    .On(Events.DisconnectionRequested).Goto(States.NotConnected)
                    .On(Events.TimerFired).Execute(ExecuteRegistration)
                    .On(Events.ConnectionFailed).Goto(States.Connecting);

                builder.WithInitialState(States.NotConnected);
                var definition = builder.Build();
                _machine = definition.CreatePassiveStateMachine("DiscoveryService");
            }
        }

        /// <summary>
        /// Stops listening for server announcements.
        /// </summary>
        private void AutoDiscoveringOnExit()
        {
            _multicastClient.StopService();
        }

        /// <summary>
        /// Starts waiting for a server announcement.
        /// </summary>
        private void AutoDiscoveringOnEnter()
        {
            State = States.AutoDiscovering;
            StartListening();
        }

        /// <summary>
        /// Joins the multicast group, retrying later if no network allows it.
        /// </summary>
        private void StartListening()
        {
            _tempo.Stop();

            // If unable to join a multicast group then auto-discover cannot work yet, try again later.
            if (!_multicastClient.StartService(Options.AutoDiscoverPort, Options.AutoDiscoverMulticastGroup))
            {
                Logger.LogError("Unable to join any multicast group for the autodiscovery feature, retrying. Is there any network allowing multicast?");
                _tempo.Interval = TimeSpan.FromSeconds(5).TotalMilliseconds;
                _tempo.Start();
            }
        }

        /// <summary>
        /// Parses a server announcement "DiscoveryServerIp=x;Port=n".
        /// </summary>
        private void MulticastClientOnDataReceived(object sender, MulticastData e)
        {
            var split = e.Message.Split(';');

            if (split.Length != 2 || !split[0].StartsWith("DiscoveryServerIp"))
                return;
            
            try
            {
                _discoveryServerHost = e.Source.Address.ToString();
                _discoveryServerPort = int.Parse(split[1].Split('=')[1]);
                _discoveryFound = true;
                _machine.Fire(Events.AutoDiscoveringFinished);
            }
            catch (Exception exception)
            {
                Logger.LogError(exception, exception.Message);
            }
        }

        /// <summary>
        /// Starts the periodic registration.
        /// </summary>
        private Task ConnectedOnEnter()
        {
            using (Logger.BeginScope(nameof(ConnectedOnEnter)))
            {
                State = States.Connected;

                // Reset timer.
                _tempo.Stop();
                _tempo.Start();
                
                return Task.CompletedTask;
            }
        }

        /// <summary>
        /// Forgets the discovered address so it is searched again.
        /// </summary>
        private void ConnectedOnExit()
        {
            using (Logger.BeginScope(nameof(ConnectedOnExit)))
            {
                _discoveryFound = false;
            }
        }

        /// <summary>
        /// Chooses the server (configured or discovered) and registers on it.
        /// </summary>
        private async Task ConnectingOnEnter()
        {
            using (Logger.BeginScope(nameof(ConnectingOnEnter)))
            {
                State = States.Connecting;

                if (string.IsNullOrEmpty(Options.DiscoveryServerHost) && !_discoveryFound)
                {
                    await _machine.Fire(Events.AutoDiscoveringNeeded);
                    return;
                }

                string discoveryServerHost = _discoveryFound ? _discoveryServerHost : Options.DiscoveryServerHost;
                int discoveryServerPort = _discoveryFound ? _discoveryServerPort : Options.Port;
                
                _targetHost = discoveryServerHost;
                _targetPort = discoveryServerPort;

                await ExecuteRegistration();
            }
        }

        /// <summary>
        /// Creates the gRPC client. The channel is reused while the address does not change.
        /// </summary>
        private void CreateClient(string host, int port)
        {
            var address = (Options.UseSecureConnection ? "https://" : "http://") + host + ":" + port;

            if (_channel != null && _channelAddress == address)
                return;

            DisposeChannel();
            Logger.LogDebug("Creating channel to " + address);

            if (IsNetFramework)
            {
                _channel = FrameworkChannelFactory.Create(host, port, Options.UseSecureConnection, Options.AllowInvalidCertificates);
                _channelAddress = address;
                _client = new DiscoveryService.DiscoveryServiceClient(_channel);
                return;
            }

            var channelOptions = new GrpcChannelOptions
            {
                Credentials = ChannelCredentials.Insecure
            };

            if (Options.UseSecureConnection)
            {
                var httpClientHandler = new HttpClientHandler();

                // Valid certificates are always accepted. Untrusted/invalid ones only if configured.
                httpClientHandler.ServerCertificateCustomValidationCallback = (message, certificate2, chain, errors) =>
                {
                    if (errors == SslPolicyErrors.None || Options.AllowInvalidCertificates)
                    {
                        return true;
                    }

                    Logger.LogError($"Invalid Certificate: {errors}, {certificate2?.Subject}, {message?.RequestUri}");
                    return false;
                };

                channelOptions.Credentials = ChannelCredentials.SecureSsl;
                channelOptions.HttpClient = new HttpClient(httpClientHandler);
                channelOptions.DisposeHttpClient = true;
            }

            _channel = GrpcChannel.ForAddress(address, channelOptions);
            _channelAddress = address;
            _client = new DiscoveryService.DiscoveryServiceClient(_channel);
        }

        /// <summary>
        /// Closes the current channel.
        /// </summary>
        private void DisposeChannel()
        {
            if (_channel is Channel nativeChannel)
            {
                // Grpc.Core channels are closed with a shutdown.
                nativeChannel.ShutdownAsync();
            }

            (_channel as IDisposable)?.Dispose();
            _channel = null;
            _channelAddress = null;
        }

        /// <summary>
        /// gRPC headers of every call, carries the api key.
        /// </summary>
        private Metadata CreateHeaders()
        {
            var headers = new Metadata();

            if (!string.IsNullOrEmpty(Options.ApiKey))
            {
                headers.Add(StaticHelpers.ApiKeyHeader, Options.ApiKey);
            }

            return headers;
        }

        /// <summary>
        /// Stops the timer.
        /// </summary>
        private Task NotConnectedOnEnter()
        {
            using (Logger.BeginScope(nameof(NotConnectedOnEnter)))
            {
                State = States.NotConnected;
                _tempo.Stop();
                return Task.CompletedTask;
            }
        }

        /// <summary>
        /// Registers on the server and schedules the next attempt.
        /// </summary>
        private async Task ExecuteRegistration()
        {
            // while registering stop the timer.
            _tempo.Stop();

            try
            {
                // Done on every attempt: creating the channel can fail while the server is not reachable.
                CreateClient(_targetHost, _targetPort);
            }
            catch (Exception e)
            {
                Logger.LogError(e, e.Message);
            }

            var dto = CalculateServiceDto();
            var result = await RegisterService(dto);

            if (result.Ok)
            {
                _refreshTime = result.RefreshRateSeconds;                
                await _machine.Fire(Events.ConnectSuccessFull);
            }
            else
            {
                _refreshTime = 5;

                // The native channel pins certificates when created, build it again in the next attempt.
                // Not needed when the server answered and only rejected the call.
                if (IsNetFramework && !_rejectedByServer)
                {
                    _channelAddress = null;
                }

                await _machine.Fire(Events.ConnectionFailed);
            }

            _tempo.Interval = TimeSpan.FromSeconds(_refreshTime).TotalMilliseconds;
            _tempo.Start();
        }

        
        /// <summary>
        /// Logs exceptions thrown by state machine actions.
        /// </summary>
        private void MachineOnTransitionExceptionThrown(object sender, TransitionExceptionEventArgs<States, Events> e)
        {
            Logger.LogError(e.Exception, e.Exception.Message);
        }


        #region IDisposable

        /// <summary>
        /// Ends a tracked request once.
        /// </summary>
        private sealed class RequestTracker : IDisposable
        {
            private readonly long _start = Stopwatch.GetTimestamp();
            private ServiceDiscoveryClient _owner;

            public RequestTracker(ServiceDiscoveryClient owner)
            {
                _owner = owner;
            }

            public void Dispose()
            {
                Interlocked.Exchange(ref _owner, null)?.EndRequest(_start);
            }
        }

        /// <summary>
        /// Dispose.
        /// </summary>
        public void Dispose()
        {
            Stop().Wait();
            _tempo.Elapsed -= TempoOnElapsed;
            _multicastClient.DataReceived -= MulticastClientOnDataReceived;
            _machine.TransitionExceptionThrown -= MachineOnTransitionExceptionThrown;
            _tempo?.Dispose();
            DisposeChannel();
        }

        #endregion
    }
}
