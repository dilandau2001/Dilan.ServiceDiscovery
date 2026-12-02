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
        /// Cached list of valid servers with service name as key.
        /// Always keep the list of valid services (enabled and healthy) given the service name.
        /// </summary>
        private readonly ConcurrentDictionary<string, ConcurrentDictionary<string, ServiceModel>> _cachedValid =
            new ConcurrentDictionary<string, ConcurrentDictionary<string, ServiceModel>>();

        /// <summary>
        /// Copy of each cached list as an array sorted by id, replaced when the list changes.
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

            ServiceModel model;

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
            }

            ContinueUpdate();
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

            var lowerScope = scope.ToLower();

            return initial
                .Where(n=> n.Scope!= null && n.Scope.ToLower().Contains(lowerScope))
                .ToList();
        }

        /// <summary>
        /// Forces a refresh.
        /// </summary>
        public void ForceRefresh()
        {
            lock (_sync)
            {
                foreach (ServiceModel item in ServiceDictionary.Values)
                {
                    if (item.HealthState != EnumServiceHealth.Offline && item.TimeoutTime < DateTimeOffset.Now)
                    {
                        item.HealthState = EnumServiceHealth.Offline;
                    }

                    // Evaluated after the time out: an offline service releases the principal token
                    // at once, so it is safe to remove it from the list.
                    EvaluatePrincipal(item, false);
                }
            }

            ContinueUpdate();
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
        private string GiveId(ServiceDto dto)
        {
            // We consider unique a combination of name, host and port.
            return $"({dto.ServiceName}-{dto.ServiceHost}-{dto.ServicePort})";
        }

        /// <summary>
        /// Checks if it is anything dirty in the list.
        /// If there is any, then raise event and clear dirties.
        /// </summary>
        private void ContinueUpdate()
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
            if (dirty.Any())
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

            ServiceDictionary.TryAdd(GiveId(comingDto), model);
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

            string serviceName = (model.ServiceName ?? string.Empty).ToLower();
            if (!_cachedValid.ContainsKey(serviceName))
            {
                _cachedValid.TryAdd(serviceName, new ConcurrentDictionary<string, ServiceModel>());
            }

            // check if cache contains current model
            bool contains = _cachedValid[serviceName].ContainsKey(model.Id);

            if (model.Enabled &&
                model.HealthState == EnumServiceHealth.Healthy &&
                !contains)
            {
                _cachedValid[serviceName].TryAdd(model.Id, model);
                UpdateSnapshot(serviceName);
            }
            else if (contains && (!model.Enabled || model.HealthState != EnumServiceHealth.Healthy))
            {
                _cachedValid[serviceName].TryRemove(model.Id, out _);
                UpdateSnapshot(serviceName);
            }
        }

        /// <summary>
        /// Replaces the array of valid services of a service name. Called inside the lock.
        /// </summary>
        private void UpdateSnapshot(string serviceName)
        {
            _snapshots[serviceName] = _cachedValid[serviceName].Values
                .OrderBy(n => n.Id, StringComparer.Ordinal)
                .ToArray();
        }

        #endregion
    }
}
