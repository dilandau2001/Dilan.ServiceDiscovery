using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Threading;

namespace Dilan.GrpcServiceDiscovery.Grpc
{
    /// <summary>
    /// Default implementation of the load balancing strategies. Every choice is done in memory,
    /// in constant time or with a single pass over the candidates, and without global locks.
    /// </summary>
    public sealed class LoadBalancer : ILoadBalancer
    {
        /// <summary>
        /// State of each service and scope: turn counter and weights of the smooth round robin.
        /// </summary>
        private readonly ConcurrentDictionary<string, GroupState> _groups =
            new ConcurrentDictionary<string, GroupState>(StringComparer.Ordinal);

        /// <summary>
        /// Seed of the random generators, one per thread because Random is not thread safe.
        /// </summary>
        private static int _seed = Environment.TickCount;

        /// <summary>
        /// Random generator of the current thread.
        /// </summary>
        [ThreadStatic]
        private static Random _random;

        /// <summary>
        /// Random generator of the current thread.
        /// </summary>
        private static Random Rnd => _random ?? (_random = new Random(Interlocked.Increment(ref _seed)));

        /// <summary>
        /// Chooses an instance.
        /// </summary>
        /// <param name="candidates">Enabled and healthy instances, always in the same order.</param>
        /// <param name="strategy">Configured strategy for this service.</param>
        /// <param name="group">Identifies the service and scope, to keep a separate state for each.</param>
        /// <param name="key">Affinity key of the caller, used by <see cref="LoadBalancingStrategy.ConsistentHash"/>.</param>
        /// <returns>The chosen instance, or null when there are no candidates.</returns>
        public ServiceModel Select(IReadOnlyList<ServiceModel> candidates, LoadBalancingStrategy strategy, string group, string key)
        {
            if (candidates == null || candidates.Count == 0)
                return null;

            var chosen = candidates.Count == 1 ? candidates[0] : Choose(candidates, strategy, group ?? string.Empty, key);
            chosen.CountAssignment();
            return chosen;
        }

        /// <summary>
        /// Applies the strategy to two or more candidates.
        /// </summary>
        private ServiceModel Choose(IReadOnlyList<ServiceModel> candidates, LoadBalancingStrategy strategy, string group, string key)
        {
            switch (strategy)
            {
                case LoadBalancingStrategy.WeightedRoundRobin:
                    return SmoothWeightedRoundRobin(candidates, State(group));
                case LoadBalancingStrategy.Random:
                    return WeightedRandom(candidates, WeightScore);
                case LoadBalancingStrategy.LeastConnections:
                    return Least(candidates, LoadScore, NoScore);
                case LoadBalancingStrategy.PowerOfTwoChoices:
                    return PowerOfTwo(candidates);
                case LoadBalancingStrategy.LeastResponseTime:
                    return Least(candidates, ResponseTimeScore, LoadScore);
                case LoadBalancingStrategy.ResourceBased:
                    return WeightedRandom(candidates, FreeCpuScore);
                case LoadBalancingStrategy.ConsistentHash:
                    return string.IsNullOrEmpty(key) ? RoundRobin(candidates, State(group)) : Rendezvous(candidates, key);
                case LoadBalancingStrategy.Principal:
                    return FirstPrincipal(candidates) ?? RoundRobin(candidates, State(group));
                default:
                    return RoundRobin(candidates, State(group));
            }
        }

        // Delegates created once: a method group would allocate a new one on every call.
        private static readonly Func<ServiceModel, double> WeightScore = n => n.LoadWeight;
        private static readonly Func<ServiceModel, double> LoadScore = Load;
        private static readonly Func<ServiceModel, double> NoScore = n => 0;
        private static readonly Func<ServiceModel, double> ResponseTimeScore = n => ResponseTime(n) * (Load(n) + 1);
        private static readonly Func<ServiceModel, double> FreeCpuScore = FreeCpuWeight;

        /// <summary>
        /// State of a group, created on first use.
        /// </summary>
        private GroupState State(string group) => _groups.GetOrAdd(group, _ => new GroupState());

        /// <summary>
        /// Requests in progress compared to the weight. The assignments since the last registration
        /// are added, because the reported value does not include them yet.
        /// </summary>
        private static double Load(ServiceModel model) =>
            (Math.Max(0, model.ActiveRequests) + model.PendingAssignments) / (double)model.LoadWeight;

        /// <summary>
        /// Reported response time, 0 when unknown so new instances get requests and measure it.
        /// </summary>
        private static double ResponseTime(ServiceModel model) =>
            double.IsNaN(model.ResponseTimeMs) ? 0 : Math.Max(0, model.ResponseTimeMs);

        /// <summary>
        /// Weight for the resource based strategy: free CPU times the weight. Unknown CPU counts as half used.
        /// Being a random choice, the callers do not rush to the instance that looked idle in the last report.
        /// </summary>
        private static double FreeCpuWeight(ServiceModel model)
        {
            var cpu = double.IsNaN(model.CpuUsage) ? 50 : Math.Min(100, Math.Max(0, model.CpuUsage));
            return Math.Max(1, 100 - cpu) * model.LoadWeight;
        }

        /// <summary>
        /// Each candidate in turn.
        /// </summary>
        private static ServiceModel RoundRobin(IReadOnlyList<ServiceModel> candidates, GroupState state)
        {
            var turn = (uint)Interlocked.Increment(ref state.Counter);
            return candidates[(int)(turn % (uint)candidates.Count)];
        }

        /// <summary>
        /// Smooth weighted round robin, as NGINX does: every candidate adds its weight to its current
        /// value, the highest wins and gives back the total. A 5-1-1 split goes a a b a c a a, not a a a a a b c.
        /// </summary>
        private static ServiceModel SmoothWeightedRoundRobin(IReadOnlyList<ServiceModel> candidates, GroupState state)
        {
            lock (state)
            {
                var current = state.Weights;
                ServiceModel best = null;
                long bestValue = 0;
                long total = 0;

                foreach (var candidate in candidates)
                {
                    current.TryGetValue(candidate.Id ?? string.Empty, out var value);
                    value += candidate.LoadWeight;
                    current[candidate.Id ?? string.Empty] = value;
                    total += candidate.LoadWeight;

                    if (best == null || value > bestValue)
                    {
                        best = candidate;
                        bestValue = value;
                    }
                }

                current[best.Id ?? string.Empty] = bestValue - total;

                // Forget the instances that are gone.
                if (current.Count > candidates.Count)
                {
                    var alive = new HashSet<string>();

                    foreach (var candidate in candidates)
                        alive.Add(candidate.Id ?? string.Empty);

                    foreach (var id in new List<string>(current.Keys))
                    {
                        if (!alive.Contains(id))
                            current.Remove(id);
                    }
                }

                return best;
            }
        }

        /// <summary>
        /// Random choice where the probability of each candidate is proportional to its weight.
        /// </summary>
        private static ServiceModel WeightedRandom(IReadOnlyList<ServiceModel> candidates, Func<ServiceModel, double> weight)
        {
            var total = 0.0;

            foreach (var candidate in candidates)
                total += weight(candidate);

            var point = Rnd.NextDouble() * total;

            foreach (var candidate in candidates)
            {
                point -= weight(candidate);

                if (point < 0)
                    return candidate;
            }

            return candidates[candidates.Count - 1];
        }

        /// <summary>
        /// The candidate with the lowest score, then the lowest second score. Ties are broken at random,
        /// so equal instances share the requests instead of the first one receiving all of them.
        /// </summary>
        private static ServiceModel Least(
            IReadOnlyList<ServiceModel> candidates,
            Func<ServiceModel, double> score,
            Func<ServiceModel, double> secondScore)
        {
            ServiceModel best = null;
            double bestScore = 0, bestSecond = 0;
            var ties = 0;

            foreach (var candidate in candidates)
            {
                var value = score(candidate);
                var second = secondScore(candidate);

                if (best == null || value < bestScore || (value == bestScore && second < bestSecond))
                {
                    best = candidate;
                    bestScore = value;
                    bestSecond = second;
                    ties = 1;
                }
                else if (value == bestScore && second == bestSecond && Rnd.Next(++ties) == 0)
                {
                    // Reservoir sampling: each tied candidate ends up chosen with the same probability.
                    best = candidate;
                }
            }

            return best;
        }

        /// <summary>
        /// Two different random candidates, keeping the less loaded one.
        /// </summary>
        private static ServiceModel PowerOfTwo(IReadOnlyList<ServiceModel> candidates)
        {
            var random = Rnd;
            var first = random.Next(candidates.Count);
            var second = random.Next(candidates.Count - 1);

            if (second >= first)
                second++;

            var a = candidates[first];
            var b = candidates[second];
            return Load(b) < Load(a) ? b : a;
        }

        /// <summary>
        /// The principal candidate, or null.
        /// </summary>
        private static ServiceModel FirstPrincipal(IReadOnlyList<ServiceModel> candidates)
        {
            foreach (var candidate in candidates)
            {
                if (candidate.Principal)
                    return candidate;
            }

            return null;
        }

        /// <summary>
        /// Weighted rendezvous hashing: the candidate with the highest score for this key wins. When a
        /// candidate goes away only its keys move, and the result does not depend on the order or on
        /// previous calls.
        /// </summary>
        private static ServiceModel Rendezvous(IReadOnlyList<ServiceModel> candidates, string key)
        {
            var keyHash = Fnv(key, 14695981039346656037UL);
            ServiceModel best = null;
            var bestScore = double.NegativeInfinity;

            foreach (var candidate in candidates)
            {
                var hash = Mix(Fnv(candidate.Id ?? string.Empty, keyHash));

                // A uniform number in (0, 1) turned into a score that keeps the weights proportional.
                var uniform = ((hash >> 11) + 0.5) / 9007199254740992.0;
                var score = -candidate.LoadWeight / Math.Log(uniform);

                if (score > bestScore)
                {
                    best = candidate;
                    bestScore = score;
                }
            }

            return best;
        }

        /// <summary>
        /// FNV-1a hash of a text, stable between processes unlike string.GetHashCode.
        /// </summary>
        private static ulong Fnv(string text, ulong hash)
        {
            foreach (var c in text)
            {
                hash = (hash ^ c) * 1099511628211UL;
            }

            return (hash ^ 0xFF) * 1099511628211UL;
        }

        /// <summary>
        /// Final mixing step of splitmix64, spreads the bits of the hash.
        /// </summary>
        private static ulong Mix(ulong value)
        {
            value = (value ^ (value >> 30)) * 0xBF58476D1CE4E5B9UL;
            value = (value ^ (value >> 27)) * 0x94D049BB133111EBUL;
            return value ^ (value >> 31);
        }

        /// <summary>
        /// Mutable state of a service and scope.
        /// </summary>
        private sealed class GroupState
        {
            /// <summary>
            /// Turn of the round robin.
            /// </summary>
            public int Counter = -1;

            /// <summary>
            /// Current values of the smooth weighted round robin, by instance id.
            /// </summary>
            public readonly Dictionary<string, long> Weights = new Dictionary<string, long>(StringComparer.Ordinal);
        }
    }
}
