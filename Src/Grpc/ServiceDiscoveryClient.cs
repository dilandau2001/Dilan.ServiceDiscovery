using Appccelerate.StateMachine;
using Appccelerate.StateMachine.AsyncMachine;
using Appccelerate.StateMachine.AsyncMachine.Events;
using Grpc.Core;
using Grpc.Net.Client;
using Microsoft.Extensions.Logging;
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Diagnostics.Metrics;
using System.Globalization;
using System.Linq;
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
        /// Publishes whether this client is connected.
        /// </summary>
        private readonly Meter _meter;

        /// <summary>
        /// Last instances found, used while the server does not answer.
        /// </summary>
        private readonly KnownServices _known = new KnownServices();

        /// <summary>
        /// Instances tested by one call to GetService.
        /// </summary>
        private const int MaxTests = 5;

        /// <summary>
        /// Instances this client cannot connect to.
        /// </summary>
        private readonly UnreachableInstances _problems = new UnreachableInstances();

        /// <summary>
        /// Only one registration at a time, and none after the farewell sent when stopping.
        /// </summary>
        private readonly SemaphoreSlim _registering = new SemaphoreSlim(1);

        /// <summary>
        /// True since Stop is called.
        /// </summary>
        private volatile bool _stopping;

        /// <summary>
        /// True since a call could not reach the server until a registration is answered. Searches do not wait
        /// for the server meanwhile if they can be answered with the known instances.
        /// </summary>
        private volatile bool _unreachable;

        /// <summary>
        /// Avoids writing the same problem in the log on every retry.
        /// </summary>
        private bool _failing;

        /// <summary>
        /// Spreads the retries, so all the clients do not come back at the same moment after a server restart.
        /// </summary>
        private readonly Random _random = new Random(Guid.NewGuid().GetHashCode());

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
            _meter = DiscoveryMetrics.ObserveConnection(() => Options.ServiceName, () => State == States.Connected);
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

                _stopping = false;
                await _machine.Start();

                if (_machine != null)
                {
                    await _machine.Fire(Events.ConnectionRequested);
                }
            }
        }

        /// <summary>
        /// Stops the client and tells the server, so it stops handing out this instance at once
        /// instead of waiting for the time out.
        /// </summary>
        public async Task Stop()
        {
            using (Logger.BeginScope(nameof(Stop)))
            {
                if (_machine== null || !_machine.IsRunning)
                    return;

                _stopping = true;
                _tempo.Stop();
                await SayGoodbye();
                await _machine.Fire(Events.DisconnectionRequested);
                await _machine.Stop();

                // When the client stops in the middle of a registration the machine does not attend the last event.
                _tempo.Stop();
                State = States.NotConnected;

                // Nothing registers anymore to find out that the server is back, so each search has to try.
                _unreachable = false;
            }
        }

        /// <summary>
        /// Registers this instance as offline, if it was registered.
        /// </summary>
        private async Task SayGoodbye()
        {
            // Waits for a registration in progress: it would arrive later and register the instance again.
            if (State != States.Connected || !await _registering.WaitAsync(Timeout))
                return;

            try
            {
                var dto = CalculateServiceDto();
                dto.HealthState = EnumServiceHealth.Offline;
                await RegisterService(dto);
            }
            finally
            {
                _registering.Release();
            }
        }

        /// <summary>
        /// Time limit of each call.
        /// </summary>
        private TimeSpan Timeout => TimeSpan.FromSeconds(Math.Max(1, Options.RequestTimeoutSeconds));

        /// <summary>
        /// Actively registers the service.
        /// </summary>
        /// <param name="dto">Registers the client into the server.</param>
        public async Task<RegisterServiceResponse> RegisterService(ServiceDto dto)
        {
            using (Logger.BeginScope(Logger.IsEnabled(LogLevel.Debug) ? nameof(RegisterService) + $"({dto})" : nameof(RegisterService)))
            {
                RegisterServiceResponse result;

                _rejectedByServer = false;

                try
                {
                    result = await _client.RegisterServiceAsync(dto, CreateHeaders(), Deadline);
                    _unreachable = false;
                }
                catch (Exception e)
                {
                    if (e is RpcException rpc && rpc.StatusCode == StatusCode.Unauthenticated)
                    {
                        _rejectedByServer = true;
                        _unreachable = false;
                        Logger.LogError("The discovery server rejected the api key.");
                    }
                    else
                    {
                        OnUnreachable(e);
                    }

                    result = new RegisterServiceResponse
                    {
                        Error = e.Message
                    };
                }

                DiscoveryMetrics.ClientSentRegistration(
                    dto?.ServiceName,
                    result.Ok ? DiscoveryMetrics.ResultOk :
                    _rejectedByServer ? DiscoveryMetrics.ResultRejected : DiscoveryMetrics.ResultError);
                LogResult(result);
                return result;
            }
        }

        /// <summary>
        /// Find all services that matches the service name and the scope. While the server does not answer, returns the
        /// instances found before, with FromCache set (see <see cref="ClientConfigurationOptions.CacheMaxAgeSeconds"/>).
        /// The instances set aside with <see cref="ReportFailure"/> go last.
        /// </summary>
        /// <param name="serviceName">Service name or tag.</param>
        /// <param name="scope">Scope of the request. If set it means that we are requesting all services from those belonging to a specific scope.</param>
        public async Task<FindServiceResponse> FindService(string serviceName, string scope = "")
        {
            using (Logger.BeginScope(nameof(FindService) + $"({serviceName}, {scope})"))
            {
                var start = Stopwatch.GetTimestamp();
                var result = await FindServiceCore(serviceName ?? string.Empty, scope ?? string.Empty);

                DiscoveryMetrics.ClientLookedUp(
                    nameof(FindService),
                    result.FromCache ? DiscoveryMetrics.ResultCache :
                    !result.Ok ? DiscoveryMetrics.ResultError :
                    result.Services.Count > 0 ? DiscoveryMetrics.ResultOk : DiscoveryMetrics.ResultNoInstance,
                    start);
                PutUnreachableLast(result);
                LogResult(result);
                return result;
            }
        }

        /// <summary>
        /// Sorts the instances so the ones that did not work are the last option.
        /// </summary>
        private void PutUnreachableLast(FindServiceResponse response)
        {
            if (!response.Services.Any(_problems.Contains))
                return;

            var sorted = response.Services.OrderBy(_problems.Contains).ToList();
            response.Services.Clear();
            response.Services.AddRange(sorted);
        }

        /// <summary>
        /// Asks the server for the instances of a service, or takes the known ones if it does not answer.
        /// </summary>
        private async Task<FindServiceResponse> FindServiceCore(string name, string scope)
        {
            if (_unreachable && FindKnown(name, scope) is FindServiceResponse known)
                return known;

            try
            {
                var result = await _client.FindServiceAsync(
                    new FindServiceRequest { Name = name, Scope = scope }, CreateHeaders(), Deadline);

                if (result.Ok && CacheMaxAge > TimeSpan.Zero)
                {
                    _known.Store(name, scope, result.Services, result.WarmingUp);

                    // After a restart the server does not know yet all the services.
                    if (result.WarmingUp && result.Services.Count == 0)
                        return FindKnown(name, scope) ?? result;
                }

                return result;
            }
            catch (Exception e)
            {
                return (IsServerDown(e) ? FindKnown(name, scope) : null) ?? new FindServiceResponse { Error = e.Message };
            }
        }

        /// <summary>
        /// Answer with the known instances, or null if there are none.
        /// </summary>
        private FindServiceResponse FindKnown(string name, string scope)
        {
            var services = _known.Find(name, scope, CacheMaxAge);

            if (services == null)
                return null;

            var response = new FindServiceResponse { Ok = true, FromCache = true };
            response.Services.AddRange(services);
            return response;
        }

        /// <summary>
        /// Chooses one of the known instances, or null if there are none.
        /// </summary>
        private GetServiceResponse GetKnown(string name, string scope, string key)
        {
            // The server uses the address of the caller when there is no key.
            var affinity = string.IsNullOrEmpty(key) ? Options.ServiceAddress : key;
            var service = _known.Select(name, scope, affinity, _problems.Of(name), CacheMaxAge, out var strategy, out var none);

            return service == null
                ? null
                : new GetServiceResponse { Ok = true, FromCache = true, Service = service, Strategy = strategy, AllUnreachable = none };
        }

        /// <summary>
        /// How old the known instances can be.
        /// </summary>
        private TimeSpan CacheMaxAge => TimeSpan.FromSeconds(Math.Max(0, Options.CacheMaxAgeSeconds));

        /// <summary>
        /// Moment when a call starting now must have ended.
        /// </summary>
        private DateTime Deadline => DateTime.UtcNow + Timeout;

        /// <summary>
        /// False when the server did answer, only that it refused the call. Takes note of the problem otherwise.
        /// </summary>
        private bool IsServerDown(Exception e)
        {
            if (e is RpcException rpc &&
                (rpc.StatusCode == StatusCode.Unauthenticated ||
                 rpc.StatusCode == StatusCode.PermissionDenied ||
                 rpc.StatusCode == StatusCode.Unimplemented ||
                 rpc.StatusCode == StatusCode.InvalidArgument ||
                 rpc.StatusCode == StatusCode.ResourceExhausted))
                return false;

            OnUnreachable(e);
            return true;
        }

        /// <summary>
        /// Takes note that the server could not be reached.
        /// </summary>
        private void OnUnreachable(Exception e)
        {
            _unreachable = true;

            // The connection may be dead without the system knowing it yet, so the next registration opens another.
            if (e is RpcException rpc && rpc.StatusCode == StatusCode.DeadlineExceeded)
                _channelAddress = null;
        }

        /// <summary>
        /// Writes the answer in the log when debugging.
        /// </summary>
        private void LogResult(object result)
        {
            if (Logger.IsEnabled(LogLevel.Debug))
            {
                Logger.LogDebug("Result is " + result);
            }
        }

        /// <summary>
        /// Asks for the whole list behind GetService, without making the caller wait.
        /// </summary>
        private void RefreshKnown(string name, string scope, string strategy)
        {
            if (CacheMaxAge > TimeSpan.Zero && _known.NeedsRefresh(name, scope, strategy))
            {
                // It handles its own errors.
                _ = FindServiceCore(name, scope);
            }
        }

        /// <summary>
        /// Asks the server for one instance of a service, chosen by its load balancing strategy.
        /// Call it before each request, or keep the instance for a short time. While the server does not answer,
        /// chooses among the instances found before, with FromCache set.
        /// </summary>
        /// <param name="serviceName">Service name.</param>
        /// <param name="scope">If set, only instances of this scope.</param>
        /// <param name="key">Affinity key for the consistent hash strategy, such as a user or session id.
        /// If empty the server uses the address of this caller.</param>
        /// <returns>Ok and the instance, or the error. Servers older than 1.1 answer with an error.</returns>
        public async Task<GetServiceResponse> GetService(string serviceName, string scope = "", string key = "")
        {
            var response = await GetServiceCore(serviceName, scope, key);

            // Each failure sets an instance aside, so the next one is different.
            for (var i = 1; Options.TestConnection && response.Ok && !response.AllUnreachable && !await Test(response.Service, false); i++)
            {
                if (i >= MaxTests)
                {
                    response.AllUnreachable = true;
                    break;
                }

                response = await GetServiceCore(serviceName, scope, key);
            }

            return response;
        }

        /// <summary>
        /// Tests the connection to an instance, and sets it aside if it does not work.
        /// </summary>
        /// <param name="service">The instance.</param>
        /// <param name="always">True to test it even if it worked a short time ago.</param>
        private async Task<bool> Test(ServiceDto service, bool always)
        {
            if (!always && _problems.IsTested(service))
                return true;

            var problem = await Reachability.Test(
                service.ServiceHost, service.ServicePort, TimeSpan.FromMilliseconds(Math.Max(1, Options.TestConnectionTimeoutMs)));

            if (problem != null)
            {
                ReportFailure(service, problem);
                return false;
            }

            _problems.AddTested(service);
            ReportSuccess(service);
            return true;
        }

        /// <summary>
        /// Tells that it was not possible to connect to an instance. This client stops receiving it for a while,
        /// if there are others, and the server shows the problem. The other clients are not affected.
        /// </summary>
        /// <param name="service">Instance returned by GetService or FindService.</param>
        /// <param name="reason">What happened, shown in the server.</param>
        public void ReportFailure(ServiceDto service, string reason = "")
        {
            if (service == null)
                throw new ArgumentNullException(nameof(service));

            var time = _problems.Add(service, reason, TimeSpan.FromSeconds(Math.Max(1, Options.UnreachableSeconds)));

            if (time == null)
                return;

            DiscoveryMetrics.SetAside(service);
            Logger.LogWarning(
                $"Cannot connect to {service.ServiceName} at {service.ServiceHost}:{service.ServicePort}, " +
                $"it is set aside for {time.Value.TotalSeconds:0} s. {reason}");
        }

        /// <summary>
        /// Tells that the connection to an instance works. Only needed after a <see cref="ReportFailure"/>, to
        /// forget the problem.
        /// </summary>
        /// <param name="service">Instance returned by GetService or FindService.</param>
        public void ReportSuccess(ServiceDto service)
        {
            if (service != null && _problems.Remove(service))
                Logger.LogInformation($"Connected again to {service.ServiceName} at {service.ServiceHost}:{service.ServicePort}.");
        }

        /// <summary>
        /// Calls a service: asks for an instance and, if it is not possible to connect to it, sets it aside and tries another.
        /// Other errors are thrown without trying again, because the service may have attended the request.
        /// </summary>
        /// <param name="serviceName">Service name.</param>
        /// <param name="call">The call to the instance it receives.</param>
        /// <param name="scope">If set, only instances of this scope.</param>
        /// <param name="key">Affinity key, see GetService.</param>
        /// <param name="isConnectionFailure">Decides which exceptions mean that the request was not attended, so it can be
        /// sent to another instance. By default, the connection errors of sockets, HttpClient and gRPC.</param>
        /// <param name="cancellationToken">Stops trying. Pass it also to the call.</param>
        /// <returns>The result of the call.</returns>
        /// <exception cref="ServiceUnreachableException">There is no instance, or it was not possible to connect to any.</exception>
        public async Task<T> CallService<T>(
            string serviceName,
            Func<ServiceDto, Task<T>> call,
            string scope = "",
            string key = "",
            Func<Exception, bool> isConnectionFailure = null,
            CancellationToken cancellationToken = default)
        {
            if (call == null)
                throw new ArgumentNullException(nameof(call));

            isConnectionFailure = isConnectionFailure ?? Reachability.IsConnectionFailure;
            var tried = new List<string>();
            Exception last = null;

            while (tried.Count < Math.Max(1, Options.MaxAttempts))
            {
                cancellationToken.ThrowIfCancellationRequested();
                var found = await GetService(serviceName, scope, key);

                if (!found.Ok)
                    throw new ServiceUnreachableException(serviceName, found.Error, last);

                var address = found.Service.ServiceHost + ":" + found.Service.ServicePort;

                // There are no more.
                if (tried.Contains(address))
                    break;

                tried.Add(address);

                try
                {
                    var result = await call(found.Service);
                    ReportSuccess(found.Service);
                    return result;
                }
                catch (Exception e) when (!cancellationToken.IsCancellationRequested && isConnectionFailure(e))
                {
                    last = e;
                    ReportFailure(found.Service, e.GetBaseException().Message);
                }
                catch (Exception e) when (!cancellationToken.IsCancellationRequested && Reachability.IsTimeout(e))
                {
                    // It may be a slow service that did receive the request, so it is not sent again. But if it is
                    // not possible to connect, the next call must use another instance.
                    await Test(found.Service, true);
                    throw;
                }
            }

            throw new ServiceUnreachableException(
                serviceName,
                $"It was not possible to connect to '{serviceName}'. Tried: {string.Join(", ", tried)}. " +
                "Check the network and the firewalls between this machine and them.",
                last);
        }

        /// <summary>
        /// Asks the server for an instance, or chooses a known one if it does not answer.
        /// </summary>
        private async Task<GetServiceResponse> GetServiceCore(string serviceName, string scope, string key)
        {
            var start = Stopwatch.GetTimestamp();
            var answered = true;
            serviceName = serviceName ?? string.Empty;
            scope = scope ?? string.Empty;
            var result = _unreachable ? GetKnown(serviceName, scope, key) : null;

            try
            {
                if (result == null)
                {
                    var request = new GetServiceRequest { Name = serviceName, Scope = scope, Key = key ?? string.Empty };
                    request.Excluded.AddRange(_problems.Of(serviceName));
                    result = await _client.GetServiceAsync(request, CreateHeaders(), Deadline);

                    if (result.Ok)
                    {
                        RefreshKnown(serviceName, scope, result.Strategy);
                        AvoidUnreachable(result, serviceName, scope, key);
                    }
                    else if (result.WarmingUp)
                        result = GetKnown(serviceName, scope, key) ?? result;
                    else
                        _known.Forget(serviceName, scope);
                }
            }
            catch (Exception e)
            {
                answered = false;
                result = (IsServerDown(e) ? GetKnown(serviceName, scope, key) : null) ?? new GetServiceResponse
                {
                    Error = e is RpcException rpc && rpc.StatusCode == StatusCode.Unimplemented
                        ? "The discovery server does not support GetService, update it."
                        : e.Message
                };
            }

            // The server answers without Ok when there is no instance.
            DiscoveryMetrics.ClientLookedUp(
                nameof(GetService),
                result.FromCache ? DiscoveryMetrics.ResultCache :
                result.Ok ? DiscoveryMetrics.ResultOk :
                answered ? DiscoveryMetrics.ResultNoInstance : DiscoveryMetrics.ResultError,
                start);

            if (Logger.IsEnabled(LogLevel.Debug))
            {
                Logger.LogDebug("GetService result is " + result);
            }

            return result;
        }

        /// <summary>
        /// Replaces an instance that is set aside. It happens with servers that do not know the list of excluded
        /// instances yet, or when it failed while the server was answering.
        /// </summary>
        private void AvoidUnreachable(GetServiceResponse response, string name, string scope, string key)
        {
            if (response.AllUnreachable || !_problems.Contains(response.Service))
                return;

            var other = GetKnown(name, scope, key);

            if (other == null || other.AllUnreachable)
                response.AllUnreachable = true;
            else
                response.Service = other.Service;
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
            
            AddMetadata(dto, () => ExtraData);

            foreach (var metadataProvider in _metadataProviders ?? Enumerable.Empty<IMetadataProvider>())
            {
                AddMetadata(dto, metadataProvider.GetMetadata);
            }

            dto.Unreachable.AddRange(_problems.Reports());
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
        /// Adds extra information. A failure reading it must not prevent the service from registering.
        /// </summary>
        private void AddMetadata(ServiceDto dto, Func<Dictionary<string, string>> source)
        {
            try
            {
                foreach (var pair in source() ?? new Dictionary<string, string>())
                {
                    dto.Metadata[pair.Key] = pair.Value ?? string.Empty;
                }
            }
            catch (Exception e)
            {
                Logger.LogError(e, "Some metadata could not be read: " + e.Message);
            }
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
                DiscoveryMetrics.ClientGotConnected(Options.ServiceName);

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
                _channel = FrameworkChannelFactory.Create(host, port, Options.UseSecureConnection, Options.AllowInvalidCertificates, Timeout);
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
            RegisterServiceResponse result;
            await _registering.WaitAsync();

            try
            {
                if (_stopping)
                    return;

                // Done on every attempt: creating the channel can fail while the server is not reachable.
                CreateClient(_targetHost, _targetPort);
                result = await RegisterService(CalculateServiceDto());
            }
            catch (Exception e)
            {
                // Whatever happens it must try again later.
                _unreachable = true;
                result = new RegisterServiceResponse { Error = e.Message };
            }
            finally
            {
                _registering.Release();
            }

            LogChanges(result);

            if (result.Ok)
            {
                _refreshTime = Math.Max(1, result.RefreshRateSeconds);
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

            _tempo.Interval = TimeSpan.FromSeconds(_refreshTime).TotalMilliseconds * (result.Ok ? 1 : 0.8 + _random.NextDouble() * 0.4);

            if (!_stopping)
                _tempo.Start();
        }

        /// <summary>
        /// Writes in the log when the registration starts failing and when it works again.
        /// </summary>
        private void LogChanges(RegisterServiceResponse result)
        {
            if (!result.Ok && !_failing)
                Logger.LogWarning($"Cannot register in {_targetHost}:{_targetPort}, it will keep trying. {result.Error}");
            else if (result.Ok && _failing)
                Logger.LogInformation($"Registered again in {_targetHost}:{_targetPort}.");

            _failing = !result.Ok;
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
            // In another thread: waiting here would block for ever an application with a user interface thread.
            Task.Run(Stop).Wait();
            _tempo.Elapsed -= TempoOnElapsed;
            _multicastClient.DataReceived -= MulticastClientOnDataReceived;
            _machine.TransitionExceptionThrown -= MachineOnTransitionExceptionThrown;
            _tempo?.Dispose();
            _meter.Dispose();
            DisposeChannel();
        }

        #endregion
    }
}
