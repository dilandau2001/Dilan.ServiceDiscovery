using System.Collections.Generic;

namespace Dilan.GrpcServiceDiscovery.Grpc
{
    /// <summary>
    /// Chooses one instance among the available ones. Register your own implementation to use
    /// another criterion. It is called concurrently, so it must be thread safe and fast.
    /// </summary>
    public interface ILoadBalancer
    {
        /// <summary>
        /// Chooses an instance.
        /// </summary>
        /// <param name="candidates">Enabled and healthy instances, always in the same order.</param>
        /// <param name="strategy">Configured strategy for this service.</param>
        /// <param name="group">Identifies the service and scope, to keep a separate state for each.</param>
        /// <param name="key">Affinity key of the caller, used by <see cref="LoadBalancingStrategy.ConsistentHash"/>.</param>
        /// <returns>The chosen instance, or null when there are no candidates.</returns>
        ServiceModel Select(IReadOnlyList<ServiceModel> candidates, LoadBalancingStrategy strategy, string group, string key);
    }
}
