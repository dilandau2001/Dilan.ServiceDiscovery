using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Threading;

namespace Dilan.GrpcServiceDiscovery.Grpc
{
    /// <summary>
    /// Last instances the server returned for each search, so the client keeps working while the server is down.
    /// Only searches with results are kept, so wrong names do not use memory.
    /// </summary>
    internal sealed class KnownServices
    {
        /// <summary>
        /// The list behind GetService is asked again when it is older than this.
        /// </summary>
        private static readonly TimeSpan RefreshAfter = TimeSpan.FromSeconds(30);

        private readonly ConcurrentDictionary<string, Entry> _entries =
            new ConcurrentDictionary<string, Entry>(StringComparer.OrdinalIgnoreCase);

        private readonly LoadBalancer _balancer = new LoadBalancer();

        /// <summary>
        /// Keeps the result of a search. An empty one forgets the service: the server says that there is none.
        /// </summary>
        /// <param name="name">Service searched.</param>
        /// <param name="scope">Scope searched.</param>
        /// <param name="services">Instances found.</param>
        /// <param name="partial">True when the server has just started and may not know all the instances yet:
        /// the ones known before are kept too.</param>
        public void Store(string name, string scope, IReadOnlyCollection<ServiceDto> services, bool partial)
        {
            var key = Key(name, scope);

            if (partial && services.Count == 0)
                return;

            if (services.Count == 0)
            {
                _entries.TryRemove(key, out _);
                return;
            }

            // Copies, because the caller receives the originals and can change them.
            _entries.GetOrAdd(key, _ => new Entry()).Update(services.Select(ToModel).ToArray(), partial);
        }

        /// <summary>
        /// Forgets a service.
        /// </summary>
        public void Forget(string name, string scope) => _entries.TryRemove(Key(name, scope), out _);

        /// <summary>
        /// Remembers the strategy of the server and returns true when the whole list should be asked again.
        /// GetService only receives one instance, which is not enough to balance without the server.
        /// </summary>
        public bool NeedsRefresh(string name, string scope, string strategy)
        {
            var entry = _entries.GetOrAdd(Key(name, scope), _ => new Entry());
            entry.Strategy = strategy;
            return entry.TryBeginRefresh(RefreshAfter);
        }

        /// <summary>
        /// The known instances, or null when there are none recent enough.
        /// </summary>
        public List<ServiceDto> Find(string name, string scope, TimeSpan maxAge) =>
            Get(name, scope, maxAge)?.Services.Select(n => n.ToServiceDto()).ToList();

        /// <summary>
        /// Chooses one of the known instances as the server would do, or null when there are none recent enough.
        /// </summary>
        public ServiceDto Select(
            string name, string scope, string key, ICollection<string> excluded, TimeSpan maxAge, out string strategy, out bool none)
        {
            none = false;
            var entry = Get(name, scope, maxAge);
            strategy = entry?.Strategy ?? string.Empty;

            if (entry == null)
                return null;

            Enum.TryParse(strategy, out LoadBalancingStrategy parsed);
            var candidates = Reachability.Filter(entry.Services, excluded, parsed, out none);
            return _balancer.Select(candidates, parsed, Key(name, scope).ToLowerInvariant(), key)?.ToServiceDto();
        }

        private Entry Get(string name, string scope, TimeSpan maxAge) =>
            _entries.TryGetValue(Key(name, scope), out var entry) && entry.Services.Length > 0 && entry.Age <= maxAge
                ? entry
                : null;

        private static string Key(string name, string scope) => name + "|" + scope;

        private static ServiceModel ToModel(ServiceDto dto)
        {
            var model = new ServiceModel
            {
                // Same identifier as in the server, so the consistent hash chooses the same instance.
                Id = ServerManagerLogic.GiveId(dto),
                ServiceName = dto.ServiceName,
                Address = dto.ServiceHost,
                Port = dto.ServicePort,
                HealthState = dto.HealthState,
                Scope = dto.Scope,
                Principal = dto.Principal
            };
            model.UpdateMetadata(dto.Metadata);
            return model;
        }

        private sealed class Entry
        {
            private long _updated;
            private long _refreshStarted;

            public volatile ServiceModel[] Services = Array.Empty<ServiceModel>();

            public volatile string Strategy = string.Empty;

            /// <summary>
            /// Measured with a monotonic clock: changing the date of the machine does not affect it.
            /// </summary>
            public TimeSpan Age => Since(Interlocked.Read(ref _updated));

            public void Update(ServiceModel[] services, bool keepOthers)
            {
                Services = keepOthers
                    ? services.Concat(Services.Where(n => services.All(m => m.Id != n.Id))).ToArray()
                    : services;
                Interlocked.Exchange(ref _updated, Stopwatch.GetTimestamp());
            }

            /// <summary>
            /// True for only one caller each time the list gets old.
            /// </summary>
            public bool TryBeginRefresh(TimeSpan after)
            {
                var started = Interlocked.Read(ref _refreshStarted);

                return (started == 0 || Since(started) > after) &&
                       Interlocked.CompareExchange(ref _refreshStarted, Stopwatch.GetTimestamp(), started) == started;
            }

            private static TimeSpan Since(long timestamp) =>
                TimeSpan.FromSeconds((Stopwatch.GetTimestamp() - timestamp) / (double)Stopwatch.Frequency);
        }
    }
}
