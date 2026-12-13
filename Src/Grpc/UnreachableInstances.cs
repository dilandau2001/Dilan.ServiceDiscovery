using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;

namespace Dilan.GrpcServiceDiscovery.Grpc
{
    /// <summary>
    /// Instances this client cannot connect to. The server cannot know it: a firewall or a route may only affect
    /// this machine. Each one is set aside for a time that doubles while it keeps failing, and then it is tried again.
    /// </summary>
    internal sealed class UnreachableInstances
    {
        /// <summary>
        /// The server ignores more reports than these.
        /// </summary>
        public const int MaxReports = 50;

        /// <summary>
        /// Longer reasons are cut.
        /// </summary>
        private const int MaxReasonLength = 200;

        /// <summary>
        /// Longest time an instance is set aside.
        /// </summary>
        private static readonly TimeSpan MaxTime = TimeSpan.FromMinutes(5);

        /// <summary>
        /// How long a successful connection test is valid.
        /// </summary>
        private static readonly TimeSpan TestValidity = TimeSpan.FromSeconds(30);

        private readonly ConcurrentDictionary<string, Failure> _failures =
            new ConcurrentDictionary<string, Failure>(StringComparer.Ordinal);

        private readonly ConcurrentDictionary<string, long> _tested =
            new ConcurrentDictionary<string, long>(StringComparer.Ordinal);

        private readonly object _sync = new object();

        /// <summary>
        /// Takes note of a failed connection. Returns the time the instance is set aside, or null if it already was:
        /// several calls that fail at the same time are the same problem.
        /// </summary>
        public TimeSpan? Add(ServiceDto service, string reason, TimeSpan firstTime)
        {
            var id = ServerManagerLogic.GiveId(service);

            lock (_sync)
            {
                RemoveOld();
                _tested.TryRemove(id, out _);
                _failures.TryGetValue(id, out var previous);

                if (previous != null && previous.SetAside)
                    return null;

                var time = previous == null ? firstTime : previous.Time + previous.Time;

                if (time > MaxTime)
                    time = MaxTime;

                reason = reason ?? string.Empty;
                _failures[id] = new Failure(time, new UnreachableReport
                {
                    ServiceName = service.ServiceName,
                    ServiceHost = service.ServiceHost,
                    ServicePort = service.ServicePort,
                    Reason = reason.Length > MaxReasonLength ? reason.Substring(0, MaxReasonLength) : reason
                });
                return time;
            }
        }

        /// <summary>
        /// The connection works: forgets the previous failures. Returns false if there were none.
        /// </summary>
        public bool Remove(ServiceDto service) =>
            !_failures.IsEmpty && _failures.TryRemove(ServerManagerLogic.GiveId(service), out _);

        /// <summary>
        /// True while the instance is set aside.
        /// </summary>
        public bool Contains(ServiceDto service) =>
            !_failures.IsEmpty && _failures.TryGetValue(ServerManagerLogic.GiveId(service), out var failure) && failure.SetAside;

        /// <summary>
        /// Identifiers of the instances of a service that are set aside.
        /// </summary>
        public ICollection<string> Of(string serviceName) =>
            _failures.IsEmpty
                ? (ICollection<string>)Array.Empty<string>()
                : _failures
                    .Where(n => n.Value.SetAside && string.Equals(n.Value.Report.ServiceName, serviceName, StringComparison.OrdinalIgnoreCase))
                    .Select(n => n.Key)
                    .ToList();

        /// <summary>
        /// Problems to tell the server about. They stay a while after the time is over, until the
        /// connection works or nobody tries it anymore.
        /// </summary>
        public IEnumerable<UnreachableReport> Reports()
        {
            if (_failures.IsEmpty)
                return Enumerable.Empty<UnreachableReport>();

            lock (_sync)
            {
                RemoveOld();
                return _failures.Values.Take(MaxReports).Select(n => n.Report.Clone()).ToList();
            }
        }

        /// <summary>
        /// Remembers that a connection test worked.
        /// </summary>
        public void AddTested(ServiceDto service)
        {
            // Instances that come and go must not use memory for ever.
            if (_tested.Count > 10000)
                _tested.Clear();

            _tested[ServerManagerLogic.GiveId(service)] = Stopwatch.GetTimestamp();
        }

        /// <summary>
        /// True if a connection test worked a short time ago.
        /// </summary>
        public bool IsTested(ServiceDto service) =>
            _tested.TryGetValue(ServerManagerLogic.GiveId(service), out var moment) && Since(moment) < TestValidity;

        private void RemoveOld()
        {
            foreach (var pair in _failures)
            {
                if (pair.Value.Old)
                    _failures.TryRemove(pair.Key, out _);
            }
        }

        /// <summary>
        /// Uses a monotonic clock: changing the date of the machine does not affect it.
        /// </summary>
        private static TimeSpan Since(long timestamp) =>
            TimeSpan.FromSeconds((Stopwatch.GetTimestamp() - timestamp) / (double)Stopwatch.Frequency);

        private sealed class Failure
        {
            private readonly long _moment = Stopwatch.GetTimestamp();

            public Failure(TimeSpan time, UnreachableReport report)
            {
                Time = time;
                Report = report;
            }

            public TimeSpan Time { get; }

            public UnreachableReport Report { get; }

            public bool SetAside => Since(_moment) < Time;

            /// <summary>
            /// A new failure after this is a new problem and starts with the shortest time.
            /// </summary>
            public bool Old => Since(_moment) > Time + Time + TimeSpan.FromMinutes(1);
        }
    }
}
