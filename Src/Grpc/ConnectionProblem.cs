using System;
using System.Collections.Generic;
using System.Linq;

namespace Dilan.GrpcServiceDiscovery.Grpc
{
    /// <summary>
    /// A registered service that cannot connect to another one, usually because of a firewall or the network.
    /// </summary>
    public sealed class ConnectionProblem
    {
        private ConnectionProblem(ServiceModel caller, ServiceModel target, string reason)
        {
            Caller = caller;
            Target = target;
            Reason = reason;
        }

        /// <summary>
        /// Instance that reports the problem.
        /// </summary>
        public ServiceModel Caller { get; }

        /// <summary>
        /// Instance that cannot be reached by the caller. It can work well for the others.
        /// </summary>
        public ServiceModel Target { get; }

        /// <summary>
        /// Error of the caller.
        /// </summary>
        public string Reason { get; }

        /// <summary>
        /// Current problems. Reports of callers that are offline, and about instances that are offline or not
        /// registered, are left out.
        /// </summary>
        /// <param name="instances">Registered instances.</param>
        public static IReadOnlyList<ConnectionProblem> Find(IEnumerable<ServiceModel> instances)
        {
            var online = (instances ?? Enumerable.Empty<ServiceModel>())
                .Where(n => n.HealthState != EnumServiceHealth.Offline)
                .ToList();
            var callers = online.Where(n => n.Unreachable.Count > 0).ToList();

            if (callers.Count == 0)
                return Array.Empty<ConnectionProblem>();

            var byId = online.ToDictionary(n => n.Id, StringComparer.Ordinal);

            return callers
                .SelectMany(caller => caller.Unreachable
                    .Where(n => byId.ContainsKey(n.Key))
                    .Select(n => new ConnectionProblem(caller, byId[n.Key], n.Value)))
                .ToList();
        }
    }
}
