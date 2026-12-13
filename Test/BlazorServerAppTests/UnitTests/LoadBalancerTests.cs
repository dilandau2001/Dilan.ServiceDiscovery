using System.Collections.Concurrent;
using Google.Protobuf.Collections;

namespace BlazorServerAppTests.UnitTests
{
    public class LoadBalancerTests
    {
        private readonly LoadBalancer _sut = new();

        /// <summary>
        /// Instances named a, b, c... with the given metadata.
        /// </summary>
        private static List<ServiceModel> Instances(params Dictionary<string, string>[] metadata) =>
            metadata.Select((n, i) => new ServiceModel
            {
                Id = ((char)('a' + i)).ToString(),
                ServiceName = "svc",
                Metadata = n
            }).ToList();

        private static List<ServiceModel> Instances(int count) =>
            Instances(Enumerable.Range(0, count).Select(_ => new Dictionary<string, string>()).ToArray());

        private static Dictionary<string, string> Meta(params (string Key, string Value)[] values) =>
            values.ToDictionary(n => n.Key, n => n.Value);

        private Dictionary<string, int> Count(IReadOnlyList<ServiceModel> candidates, LoadBalancingStrategy strategy, int times, string key = "")
        {
            var counts = candidates.ToDictionary(n => n.Id, _ => 0);

            for (var i = 0; i < times; i++)
            {
                counts[_sut.Select(candidates, strategy, "group", key).Id]++;
            }

            return counts;
        }

        [Theory]
        [InlineData(LoadBalancingStrategy.RoundRobin)]
        [InlineData(LoadBalancingStrategy.ConsistentHash)]
        [InlineData(LoadBalancingStrategy.ResourceBased)]
        public void WhenThereAreNoCandidatesThenNothingIsChosen(LoadBalancingStrategy strategy)
        {
            Assert.Null(_sut.Select(new List<ServiceModel>(), strategy, "group", "key"));
            Assert.Null(_sut.Select(null!, strategy, "group", "key"));
        }

        [Fact]
        public void WhenThereIsOneCandidateThenItIsChosenAndCounted()
        {
            var only = Instances(1);

            var chosen = _sut.Select(only, LoadBalancingStrategy.LeastResponseTime, "group", "");

            Assert.Same(only[0], chosen);
            Assert.Equal(1, chosen!.Assignments);
            Assert.Equal(1, chosen.PendingAssignments);
        }

        [Fact]
        public void RoundRobinTakesEachInstanceInTurn()
        {
            var candidates = Instances(3);

            var order = Enumerable.Range(0, 6).Select(_ => _sut.Select(candidates, LoadBalancingStrategy.RoundRobin, "group", "")!.Id);

            Assert.Equal("abcabc", string.Concat(order));
        }

        [Fact]
        public void RoundRobinKeepsASeparateTurnForEachGroup()
        {
            var candidates = Instances(2);

            _sut.Select(candidates, LoadBalancingStrategy.RoundRobin, "one", "");
            var other = _sut.Select(candidates, LoadBalancingStrategy.RoundRobin, "two", "");

            Assert.Equal("a", other!.Id);
        }

        [Fact]
        public void WeightedRoundRobinSpreadsTheWeightsEvenly()
        {
            // The NGINX example: weights 5, 1 and 1 give a a b a c a a.
            var candidates = Instances(Meta(("Weight", "5")), Meta(("Weight", "1")), Meta());

            var order = Enumerable.Range(0, 14).Select(_ => _sut.Select(candidates, LoadBalancingStrategy.WeightedRoundRobin, "group", "")!.Id);

            Assert.Equal("aabacaaaabacaa", string.Concat(order));
        }

        [Fact]
        public void WeightedRoundRobinForgetsInstancesThatAreGone()
        {
            var candidates = Instances(Meta(("Weight", "3")), Meta(("Weight", "1")));
            Count(candidates, LoadBalancingStrategy.WeightedRoundRobin, 5);

            var remaining = candidates.Skip(1).ToList();
            var counts = Count(remaining, LoadBalancingStrategy.WeightedRoundRobin, 4);

            Assert.Equal(4, counts["b"]);
        }

        [Fact]
        public void RandomFollowsTheWeights()
        {
            var candidates = Instances(Meta(("Weight", "3")), Meta(("Weight", "1")));

            var counts = Count(candidates, LoadBalancingStrategy.Random, 8000);

            Assert.InRange(counts["a"], 5600, 6400);
        }

        [Fact]
        public void LeastConnectionsChoosesTheLeastLoadedForItsWeight()
        {
            var candidates = Instances(
                Meta(("ActiveRequests", "4")),
                Meta(("ActiveRequests", "6"), ("Weight", "3")),
                Meta(("ActiveRequests", "3")));

            var chosen = _sut.Select(candidates, LoadBalancingStrategy.LeastConnections, "group", "");

            Assert.Equal("b", chosen!.Id);
        }

        [Fact]
        public void LeastConnectionsCountsWhatWasHandedOutSinceTheLastReport()
        {
            // Without reports it spreads the requests instead of sending them all to the same instance.
            var candidates = Instances(3);

            var counts = Count(candidates, LoadBalancingStrategy.LeastConnections, 30);

            Assert.All(counts.Values, n => Assert.Equal(10, n));
        }

        [Fact]
        public void PowerOfTwoChoicesNeverChoosesTheMostLoaded()
        {
            var candidates = Instances(
                Meta(("ActiveRequests", "1")),
                Meta(("ActiveRequests", "1000")),
                Meta(("ActiveRequests", "2")));

            var counts = Count(candidates, LoadBalancingStrategy.PowerOfTwoChoices, 300);

            Assert.Equal(0, counts["b"]);
            Assert.True(counts["a"] > 0 && counts["c"] > 0);
        }

        [Fact]
        public void LeastResponseTimeChoosesTheFastest()
        {
            var candidates = Instances(
                Meta(("ResponseTimeMs", "80")),
                Meta(("ResponseTimeMs", "12.5")),
                Meta(("ResponseTimeMs", "40")));

            var chosen = _sut.Select(candidates, LoadBalancingStrategy.LeastResponseTime, "group", "");

            Assert.Equal("b", chosen!.Id);
        }

        [Fact]
        public void LeastResponseTimeAvoidsAFastInstanceThatIsVeryBusy()
        {
            var candidates = Instances(
                Meta(("ResponseTimeMs", "10"), ("ActiveRequests", "50")),
                Meta(("ResponseTimeMs", "20"), ("ActiveRequests", "1")));

            var chosen = _sut.Select(candidates, LoadBalancingStrategy.LeastResponseTime, "group", "");

            Assert.Equal("b", chosen!.Id);
        }

        [Fact]
        public void ResourceBasedPrefersFreeCpu()
        {
            // Both formats: the old clients write the Cpu with the culture of their machine.
            var candidates = Instances(Meta(("Cpu", "90,00%")), Meta(("Cpu", "10.00%")));

            var counts = Count(candidates, LoadBalancingStrategy.ResourceBased, 2000);

            Assert.True(counts["b"] > counts["a"] * 3, $"a={counts["a"]} b={counts["b"]}");
        }

        [Fact]
        public void ConsistentHashGivesTheSameInstanceToTheSameKey()
        {
            var candidates = Instances(5);

            var first = _sut.Select(candidates, LoadBalancingStrategy.ConsistentHash, "group", "user-42");
            var reversed = Enumerable.Reverse(candidates).ToList();

            for (var i = 0; i < 20; i++)
            {
                Assert.Same(first, _sut.Select(candidates, LoadBalancingStrategy.ConsistentHash, "group", "user-42"));
                Assert.Same(first, _sut.Select(reversed, LoadBalancingStrategy.ConsistentHash, "group", "user-42"));
            }
        }

        [Fact]
        public void ConsistentHashOnlyMovesTheKeysOfARemovedInstance()
        {
            var candidates = Instances(5);
            var keys = Enumerable.Range(0, 2000).Select(n => "key" + n).ToList();
            var before = keys.ToDictionary(n => n, n => _sut.Select(candidates, LoadBalancingStrategy.ConsistentHash, "group", n)!.Id);

            var withoutC = candidates.Where(n => n.Id != "c").ToList();

            foreach (var key in keys)
            {
                var after = _sut.Select(withoutC, LoadBalancingStrategy.ConsistentHash, "group", key)!.Id;

                if (before[key] != "c")
                    Assert.Equal(before[key], after);
            }

            // And the keys were spread among all of them.
            Assert.All(before.Values.GroupBy(n => n), n => Assert.InRange(n.Count(), 300, 500));
        }

        [Fact]
        public void ConsistentHashWithoutKeyTakesTurns()
        {
            var candidates = Instances(2);

            var order = Enumerable.Range(0, 4).Select(_ => _sut.Select(candidates, LoadBalancingStrategy.ConsistentHash, "group", "")!.Id);

            Assert.Equal("abab", string.Concat(order));
        }

        [Fact]
        public void PrincipalChoosesThePrincipalOrTakesTurns()
        {
            var candidates = Instances(3);
            candidates[1].Principal = true;

            Assert.All(Enumerable.Range(0, 5), _ =>
                Assert.Equal("b", _sut.Select(candidates, LoadBalancingStrategy.Principal, "group", "")!.Id));

            candidates[1].Principal = false;
            var counts = Count(candidates, LoadBalancingStrategy.Principal, 3);
            Assert.All(counts.Values, n => Assert.Equal(1, n));
        }

        [Fact]
        public void ChoosingFromManyThreadsCountsEveryChoice()
        {
            var candidates = Instances(Meta(("Weight", "2")), Meta(), Meta(("Weight", "3")));
            var strategies = Enum.GetValues<LoadBalancingStrategy>();
            var errors = new ConcurrentBag<Exception>();

            Parallel.For(0, 9000, i =>
            {
                try
                {
                    Assert.NotNull(_sut.Select(candidates, strategies[i % strategies.Length], "group", "k" + (i % 10)));
                }
                catch (Exception e)
                {
                    errors.Add(e);
                }
            });

            Assert.Empty(errors);
            Assert.Equal(9000, candidates.Sum(n => n.Assignments));
        }

        [Fact]
        public void WrongLoadValuesAreIgnored()
        {
            var model = Instances(Meta(("Weight", "-3"), ("ActiveRequests", "x"), ("ResponseTimeMs", "NaN"), ("Cpu", "")))[0];

            Assert.Equal(1, model.LoadWeight);
            Assert.Equal(0, model.ActiveRequests);
            Assert.True(double.IsNaN(model.ResponseTimeMs));
            Assert.True(double.IsNaN(model.CpuUsage));

            model.UpdateMetadata(new MapField<string, string> { { "Weight", "99999" }, { "Cpu", "12.5%" } });

            Assert.Equal(LoadMetadataKeys.MaxWeight, model.LoadWeight);
            Assert.Equal(12.5, model.CpuUsage);
        }

        [Fact]
        public void AReportOfTheLoadResetsThePendingAssignments()
        {
            using var logic = new ServerManagerLogic(new ServiceConfigurationOptions());
            var dto = new ServiceDto { ServiceName = "svc", ServiceHost = "h", ServicePort = 1, HealthState = EnumServiceHealth.Healthy };
            var model = logic.AddOrUpdate(dto);
            _sut.Select(new[] { model, new ServiceModel { Id = "z" } }, LoadBalancingStrategy.Principal, "group", "");
            Assert.Equal(1, model.PendingAssignments);

            // Without the requests in progress the count goes on: nothing says those requests ended.
            logic.AddOrUpdate(dto);
            Assert.Equal(1, model.PendingAssignments);

            dto.Metadata.Add(LoadMetadataKeys.ActiveRequests, "3");
            logic.AddOrUpdate(dto);
            Assert.Equal(0, model.PendingAssignments);
            Assert.Equal(1, model.Assignments);
        }

        [Fact]
        public void ANewInstanceStartsWithTheCountOfTheLeastUsedOne()
        {
            using var logic = new ServerManagerLogic(new ServiceConfigurationOptions());
            ServiceDto Dto(int port) => new() { ServiceName = "svc", ServiceHost = "h", ServicePort = port, HealthState = EnumServiceHealth.Healthy };
            var first = logic.AddOrUpdate(Dto(1));
            var second = logic.AddOrUpdate(Dto(2));
            for (var i = 0; i < 40; i++) _sut.Select(logic.FindService("svc"), LoadBalancingStrategy.RoundRobin, "group", "");

            var late = logic.AddOrUpdate(Dto(3));

            Assert.Equal(20, late.PendingAssignments);
            var counts = Enumerable.Range(0, 30).Select(_ => _sut.Select(logic.FindService("svc"), LoadBalancingStrategy.LeastConnections, "g2", "")!.Port)
                .GroupBy(n => n).ToDictionary(g => g.Key, g => g.Count());
            Assert.All(counts.Values, n => Assert.Equal(10, n));
        }
    }
}
