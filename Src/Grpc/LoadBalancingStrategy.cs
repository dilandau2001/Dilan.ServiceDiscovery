namespace Dilan.GrpcServiceDiscovery.Grpc
{
    /// <summary>
    /// How the server chooses one instance when a client calls GetService.
    /// Only enabled and healthy instances take part. The names follow the usual load balancers
    /// (NGINX, HAProxy, Envoy, F5).
    /// </summary>
    /// <remarks>
    /// The calls do not go through the discovery server, so it only knows what the services report
    /// in their metadata (see <see cref="LoadMetadataKeys"/>) and the instances it has handed out
    /// since each service registered for the last time.
    /// </remarks>
    public enum LoadBalancingStrategy
    {
        /// <summary>
        /// Each instance in turn. The default, simple and predictable.
        /// </summary>
        RoundRobin = 0,

        /// <summary>
        /// In turn, but each instance receives a share proportional to its weight, spread evenly
        /// (smooth weighted round robin). Also known as Ratio.
        /// </summary>
        WeightedRoundRobin = 1,

        /// <summary>
        /// A random instance, taking the weights into account.
        /// </summary>
        Random = 2,

        /// <summary>
        /// The instance with the fewest requests in progress compared to its weight.
        /// Services report their requests with ServiceDiscoveryClient.TrackRequest.
        /// </summary>
        LeastConnections = 3,

        /// <summary>
        /// Two random instances, keeping the one with fewer requests in progress compared to its weight.
        /// Almost as good as least connections, and the callers do not rush to the same instance
        /// while the reported data is a few seconds old.
        /// </summary>
        PowerOfTwoChoices = 4,

        /// <summary>
        /// The instance with the lowest response time, weighted by its requests in progress.
        /// Services report it with ServiceDiscoveryClient.TrackRequest. Also known as Fastest or Least time.
        /// </summary>
        LeastResponseTime = 5,

        /// <summary>
        /// Random choice where instances with more free CPU are more likely to be chosen (dynamic ratio).
        /// Uses the Cpu value of SystemInfoMetadataProvider.
        /// </summary>
        ResourceBased = 6,

        /// <summary>
        /// The same key always gets the same instance while it is available, and only the keys of an
        /// instance that goes away move to others (rendezvous hashing). The key is the one sent by
        /// the caller, or its IP address if empty. Also known as sticky sessions, IP hash or ring hash.
        /// </summary>
        ConsistentHash = 7,

        /// <summary>
        /// Always the principal instance, the others only when there is no principal (active - passive).
        /// </summary>
        Principal = 8
    }
}
