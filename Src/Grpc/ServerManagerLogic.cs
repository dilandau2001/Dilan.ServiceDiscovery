using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Timers;

namespace Dilan.GrpcServiceDiscovery.Grpc
{
    /// <summary>
    /// Implementation of the server manager logic.
    /// </summary>
    public sealed class ServerManagerLogic : IServerManagerLogic
    {
        /// <summary>
        /// Server configuration.
        /// </summary>
        private readonly ServiceConfigurationOptions _options;

        /// <summary>
        /// Periodically marks as offline the services that stopped registering.
        /// </summary>
        private readonly Timer _tempo;

        /// <summary>
        /// Dictionary where key is tokenPassing group and value is service model identifier.
        /// Only one identifier per group can exist.
        /// </summary>
        private readonly ConcurrentDictionary<string, string> _tokenPassingDictionary = new ConcurrentDictionary<string, string>();

        /// <summary>
        /// Longest accepted service name, host or scope.
        /// </summary>
        private const int MaxTextLength = 256;

        /// <summary>
        /// Maximum size of the metadata of an instance, in characters.
        /// </summary>
        private const int MaxMetadataLength = 64 * 1024;

        /// <summary>
        /// Available instances (enabled and healthy) of each service name, sorted by id. The array is replaced when it changes.
        /// Searches read it without locks and the load balancer gets the instances always in the same order.
        /// </summary>
        private readonly ConcurrentDictionary<string, ServiceModel[]> _snapshots =
            new ConcurrentDictionary<string, ServiceModel[]>(StringComparer.OrdinalIgnoreCase);

        /// <summary>
        /// Avoids evaluating time outs after dispose.
        /// </summary>
        private bool _disposed;

        /// <summary>
        /// Registrations arrive on gRPC threads while the timer evaluates time outs.
        /// </summary>
        private readonly object _sync = new object();

        /// <summary>
        /// Initializes a new instance of the ServerManagerLogic class.
        /// </summary>
        public ServerManagerLogic(
            ServiceConfigurationOptions options)
        {
            _options = options;
            ServiceDictionary = new ConcurrentDictionary<string, ServiceModel>();
            _tempo = new Timer(options.TimeOutCheckingTimeMs);
            _tempo.Elapsed += TempoOnElapsed;
            _tempo.Start();
        }

        /// <summary>
        /// Event that occurs when any part of the current list has changed.
        /// </summary>
        public event EventHandler ServiceModelListChanged;
        
        /// <summary>
        /// Gets or sets the list of available services.
        /// </summary>
        public ConcurrentDictionary<string, ServiceModel> ServiceDictionary { get; }

        /// <summary>
        /// Add or updates service list.
        /// </summary>
        /// <param name="dto"></param>
        public ServiceModel AddOrUpdate(ServiceDto dto)
        {
            if (dto == null)
            {
                return null;
            }

            Validate(dto);
            ServiceModel model;
            bool changed;

            lock (_sync)
            {
                var id = GiveId(dto);

                if (ServiceDictionary.TryGetValue(id, out model))
                {
                    AddOrUpdateContinueExists(dto, model);
                }
                else
                {
                    model = AddOrUpdateContinueDoesNotExists(dto, id);

                    if (_snapshots.TryGetValue(dto.ServiceName ?? string.Empty, out var others) && others.Length > 0)
                        model.StartPendingAssignments(others.Min(n => n.PendingAssignments));
                }

                EvaluatePrincipal(model, true);
                model.UpdateUnreachable(dto.Unreachable);

                // Only this instance has changed. Looking at all of them here would make each registration
                // slower the more instances there are.
                changed = model.Dirty;
                model.Dirty = false;
            }

            // Raised outside the lock so handlers cannot deadlock the registrations.
            if (changed)
            {
                ServiceModelListChanged?.Invoke(this, EventArgs.Empty);
            }

            return model;
        }

        /// <summary>
        /// Returns the list of services that are healthy.
        /// </summary>1
        /// <param name="serviceName"></param>
        /// <param name="scope"></param>
        /// <returns></returns>
        public List<ServiceModel> FindService(string serviceName, string scope = "")
        {
            if (!_snapshots.TryGetValue(serviceName ?? string.Empty, out var initial))
                return new List<ServiceModel>();
            
            if (string.IsNullOrEmpty(scope))
                return new List<ServiceModel>(initial);

            return initial
                .Where(n => n.Scope != null && n.Scope.IndexOf(scope, StringComparison.OrdinalIgnoreCase) >= 0)
                .ToList();
        }

        /// <summary>
        /// Forces a refresh.
        /// </summary>
        public void ForceRefresh()
        {
            var removed = false;

            lock (_sync)
            {
                foreach (ServiceModel item in ServiceDictionary.Values)
                {
                    if (item.HealthState != EnumServiceHealth.Offline && item.TimeoutTime < DateTimeOffset.Now)
                    {
                        item.HealthState = EnumServiceHealth.Offline;
                        DiscoveryMetrics.Expired(item.ServiceName);
                    }

                    // Evaluated after the time out: an offline service releases the principal token
                    // at once, so it is safe to remove it from the list.
                    EvaluatePrincipal(item, false);

                    if (IsForgotten(item))
                    {
                        removed |= ServiceDictionary.TryRemove(item.Id, out _);
                    }
                }
            }

            ContinueUpdate(removed);
        }

        #region IDisposable

        /// <summary>Performs application-defined tasks associated with freeing, releasing, or resetting unmanaged resources.</summary>
        public void Dispose()
        {
            _disposed = true;
            _tempo.Stop();
            _tempo.Elapsed -= TempoOnElapsed;
            _tempo.Dispose();
        }

        #endregion

        #region Private

        /// <summary>
        /// From a service dto returns a string that should be unique for this service.
        /// Right now it is a combination of service name, ip and port.
        /// So the same service cannot be listening from the same ip at the same port.
        /// </summary>
        /// <param name="dto"></param>
        /// <returns></returns>
        internal static string GiveId(ServiceDto dto)
        {
            return GiveId(dto.ServiceName, dto.ServiceHost, dto.ServicePort);
        }

        /// <summary>
        /// We consider unique a combination of name, host and port.
        /// </summary>
        internal static string GiveId(string name, string host, int port) => $"({name}-{host}-{port})";

        /// <summary>
        /// True when an instance has been offline for so long that it is not worth keeping it.
        /// </summary>
        private bool IsForgotten(ServiceModel model) =>
            _options.RemoveOfflineAfterSeconds > 0 &&
            model.HealthState == EnumServiceHealth.Offline &&
            model.Enabled &&
            model.LastRefreshTime < DateTimeOffset.Now - TimeSpan.FromSeconds(_options.RemoveOfflineAfterSeconds);

        /// <summary>
        /// Rejects registrations that make no sense or are abnormally big.
        /// </summary>
        private static void Validate(ServiceDto dto)
        {
            if (dto.ServiceName.Length > MaxTextLength || dto.ServiceHost.Length > MaxTextLength || dto.Scope.Length > MaxTextLength)
                throw new ArgumentException($"The service name, host and scope can have up to {MaxTextLength} characters.");

            if (dto.ServicePort < 0 || dto.ServicePort > 65535)
                throw new ArgumentException("The service port must be between 0 and 65535.");

            if (dto.Unreachable.Any(n => n.Reason.Length > MaxTextLength || n.ServiceName.Length > MaxTextLength || n.ServiceHost.Length > MaxTextLength))
                throw new ArgumentException($"The texts of the unreachable instances can have up to {MaxTextLength} characters.");

            if (dto.Metadata.Sum(n => (long)n.Key.Length + n.Value.Length) > MaxMetadataLength)
                throw new ArgumentException($"The metadata can have up to {MaxMetadataLength} characters.");
        }

        /// <summary>
        /// Checks if it is anything dirty in the list.
        /// If there is any, then raise event and clear dirties.
        /// </summary>
        private void ContinueUpdate(bool removed)
        {
            List<ServiceModel> dirty;

            lock (_sync)
            {
                dirty = ServiceDictionary.Values.Where(n => n.Dirty).ToList();

                foreach (var serviceModel in dirty)
                {
                    serviceModel.Dirty = false;
                }
            }

            // Raised outside the lock so handlers cannot deadlock the registrations.
            if (removed || dirty.Any())
            {
                ServiceModelListChanged?.Invoke(this, EventArgs.Empty);
            }
        }

        /// <summary>
        /// Add or update when service already in the list.
        /// </summary>
        /// <param name="comingDto"></param>
        /// <param name="model"></param>
        private void AddOrUpdateContinueExists(ServiceDto comingDto, ServiceModel model)
        {
            // The principal belongs to a scope: changing it leaves the old one free for another instance.
            if (model.Principal && model.Scope != comingDto.Scope)
            {
                _tokenPassingDictionary.TryRemove(model.TokenPassingGroupName, out _);
                model.Principal = false;
            }

            model.ServiceName = comingDto.ServiceName;
            model.Address = comingDto.ServiceHost;
            model.Port = comingDto.ServicePort;
            model.HealthState = comingDto.HealthState;
            model.LastRefreshTime = DateTimeOffset.Now;
            model.TimeoutTime = DateTimeOffset.Now + TimeSpan.FromSeconds(_options.TimeOutInSeconds);
            model.Scope = comingDto.Scope;
            model.UpdateMetadata(comingDto.Metadata);

            // Only a report of the requests in progress includes what was handed out before. Without it the count
            // keeps growing, so the balancers that use it still compare the instances fairly.
            if (comingDto.Metadata.ContainsKey(LoadMetadataKeys.ActiveRequests))
                model.ResetPendingAssignments();
        }

        /// <summary>
        /// Add or update when service not in the list.
        /// </summary>
        /// <param name="comingDto"></param>
        /// <param name="id">Unique identifier of this service.</param>
        private ServiceModel AddOrUpdateContinueDoesNotExists(ServiceDto comingDto, string id)
        {
            if (ServiceDictionary.Count >= _options.MaxInstances)
                throw new InvalidOperationException($"The server already has the maximum of {_options.MaxInstances} instances.");

            var model = new ServiceModel
            {
                Id = id,
                ServiceName = comingDto.ServiceName,
                Address = comingDto.ServiceHost,
                Port = comingDto.ServicePort,
                HealthState = comingDto.HealthState,
                StartTime = DateTimeOffset.Now,
                LastRefreshTime = DateTimeOffset.Now,
                Scope = comingDto.Scope,
                TimeoutTime = DateTimeOffset.Now + TimeSpan.FromSeconds(_options.TimeOutInSeconds)
            };

            model.UpdateMetadata(comingDto.Metadata);

            ServiceDictionary.TryAdd(id, model);
            return model;
        }
        
        /// <summary>
        /// Occurs when the timer has to check for timed out items.
        /// </summary>
        private void TempoOnElapsed(object sender, ElapsedEventArgs e)
        {
            if (_disposed)
                return;

            ForceRefresh();
        }

        /// <summary>
        /// Decides if the service model should be the principal one among all services
        /// belonging to the same group. Only one service with the same ServiceName+Environment
        /// can be the principal one.
        /// </summary>
        /// <param name="model"></param>
        /// <param name="allowPrincipalSet">Under the correct conditions allow setting Principal to true.</param>
        private void EvaluatePrincipal(ServiceModel model, bool allowPrincipalSet)
        {
            string groupName = model.TokenPassingGroupName;

            // if principal is no longer healthy or enabled.
            if ((!model.Enabled || model.HealthState != EnumServiceHealth.Healthy) &&
                model.Principal)
            {
                model.Principal = false;
                _tokenPassingDictionary.TryRemove(groupName, out _);
            }
            // if there is no principal and this service is valid, make it principal.
            else if (model.HealthState == EnumServiceHealth.Healthy &&
                     model.Enabled &&
                     allowPrincipalSet &&
                     !_tokenPassingDictionary.ContainsKey(groupName))
            {
                model.Principal = true;
                _tokenPassingDictionary.TryAdd(groupName, model.Id);
            }

            UpdateSnapshot(model);
        }

        /// <summary>
        /// Adds or removes an instance in the array of available ones of its service. Called inside the lock.
        /// </summary>
        private void UpdateSnapshot(ServiceModel model)
        {
            var serviceName = model.ServiceName ?? string.Empty;
            var available = model.Enabled && model.HealthState == EnumServiceHealth.Healthy;

            if (!_snapshots.TryGetValue(serviceName, out var current))
                current = Array.Empty<ServiceModel>();

            var index = Array.BinarySearch(current, model, ById);

            if (available == index >= 0)
                return;

            var updated = new List<ServiceModel>(current);

            if (available)
                updated.Insert(~index, model);
            else
                updated.RemoveAt(index);

            if (updated.Count == 0)
                _snapshots.TryRemove(serviceName, out _);
            else
                _snapshots[serviceName] = updated.ToArray();
        }

        /// <summary>
        /// Order of the available instances.
        /// </summary>
        private static readonly IComparer<ServiceModel> ById =
            Comparer<ServiceModel>.Create((a, b) => string.CompareOrdinal(a.Id, b.Id));

        #endregion
    }
}
