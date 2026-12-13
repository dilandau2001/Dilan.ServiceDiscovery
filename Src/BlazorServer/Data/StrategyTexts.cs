using Dilan.GrpcServiceDiscovery.Grpc;

namespace Dilan.GrpcServiceDiscovery.BlazorServer.Data
{
    /// <summary>
    /// Texts of the load balancing strategies, used by the settings and the manual.
    /// </summary>
    public static class StrategyTexts
    {
        /// <summary>
        /// Short name.
        /// </summary>
        public static string Title(LoadBalancingStrategy strategy) => strategy switch
        {
            LoadBalancingStrategy.RoundRobin => "Round robin",
            LoadBalancingStrategy.WeightedRoundRobin => "Weighted round robin",
            LoadBalancingStrategy.Random => "Random",
            LoadBalancingStrategy.LeastConnections => "Least connections",
            LoadBalancingStrategy.PowerOfTwoChoices => "Power of two choices",
            LoadBalancingStrategy.LeastResponseTime => "Least response time",
            LoadBalancingStrategy.ResourceBased => "Resource based (CPU)",
            LoadBalancingStrategy.ConsistentHash => "Consistent hash (sticky)",
            LoadBalancingStrategy.Principal => "Principal (active - passive)",
            _ => strategy.ToString()
        };

        /// <summary>
        /// What it does and when to use it.
        /// </summary>
        public static string Help(LoadBalancingStrategy strategy) => strategy switch
        {
            LoadBalancingStrategy.RoundRobin => "Each instance in turn. Simple and predictable, good when the instances are alike.",
            LoadBalancingStrategy.WeightedRoundRobin => "In turn, giving each instance a share proportional to its Weight (client option). For machines of different power.",
            LoadBalancingStrategy.Random => "A random instance, more likely the higher its Weight.",
            LoadBalancingStrategy.LeastConnections => "The instance with the fewest requests in progress for its Weight. Services report them with TrackRequest; without it, the fewest handed out since the last report.",
            LoadBalancingStrategy.PowerOfTwoChoices => "Two random instances, keeping the one with fewer requests in progress. Avoids every caller rushing to the same instance with data a few seconds old.",
            LoadBalancingStrategy.LeastResponseTime => "The fastest instance, taking into account its requests in progress. Services report it with TrackRequest.",
            LoadBalancingStrategy.ResourceBased => "Random, more likely the more free CPU an instance has. Uses the Cpu of SystemInfoMetadataProvider.",
            LoadBalancingStrategy.ConsistentHash => "The same key always gets the same instance (sessions, caches). The key is sent by the caller, or its IP address.",
            LoadBalancingStrategy.Principal => "Always the principal instance, the others only when there is no principal.",
            _ => string.Empty
        };
    }
}
