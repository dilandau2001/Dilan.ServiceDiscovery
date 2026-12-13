using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.Diagnostics.Metrics;
using System.Linq;

namespace Dilan.GrpcServiceDiscovery.Grpc
{
    /// <summary>
    /// Metrics of the server and of the client, published with System.Diagnostics.Metrics. They cost almost nothing
    /// until something listens to them, such as OpenTelemetry or dotnet-counters.
    /// </summary>
    public static class DiscoveryMetrics
    {
        /// <summary>
        /// Name of the meter to listen to, for example AddMeter(DiscoveryMetrics.MeterName) in OpenTelemetry.
        /// </summary>
        public const string MeterName = "Dilan.ServiceDiscovery";

        /// <summary>
        /// Instances registered in the server, by service and state.
        /// </summary>
        public const string ServerInstances = "service_discovery.server.instances";

        /// <summary>
        /// Registrations received by the server, by service and result.
        /// </summary>
        public const string ServerRegistrations = "service_discovery.server.registrations";

        /// <summary>
        /// Instances marked as offline because they stopped registering, by service.
        /// </summary>
        public const string ServerExpirations = "service_discovery.server.expirations";

        /// <summary>
        /// Calls rejected because of the api key, by method.
        /// </summary>
        public const string ServerRejectedCalls = "service_discovery.server.rejected_calls";

        /// <summary>
        /// Searches attended by the server, by method, service and result.
        /// </summary>
        public const string ServerLookups = "service_discovery.server.lookups";

        /// <summary>
        /// Seconds the server needs to attend a search, by method.
        /// </summary>
        public const string ServerLookupDuration = "service_discovery.server.lookup.duration";

        /// <summary>
        /// Times each instance was chosen by the load balancer, by service, address and strategy.
        /// </summary>
        public const string ServerAssignments = "service_discovery.server.assignments";

        /// <summary>
        /// Registered callers that cannot connect to an instance, by caller, service and address.
        /// </summary>
        public const string ServerConnectionProblems = "service_discovery.server.connection_problems";

        /// <summary>
        /// Times the client set an instance aside because it could not connect to it, by service and address.
        /// </summary>
        public const string ClientUnreachable = "service_discovery.client.unreachable";

        /// <summary>
        /// 1 while the client is registered in a server and 0 otherwise, by service.
        /// </summary>
        public const string ClientConnected = "service_discovery.client.connected";

        /// <summary>
        /// Times the client got connected, by service. More than one means that it lost the connection.
        /// </summary>
        public const string ClientConnections = "service_discovery.client.connections";

        /// <summary>
        /// Registrations sent by the client, by service and result.
        /// </summary>
        public const string ClientRegistrations = "service_discovery.client.registrations";

        /// <summary>
        /// Seconds the client waits for a search, including the network, by method and result.
        /// </summary>
        public const string ClientLookupDuration = "service_discovery.client.lookup.duration";

        internal const string ResultOk = "ok";
        internal const string ResultError = "error";
        internal const string ResultRejected = "rejected";
        internal const string ResultNoInstance = "no_instance";
        internal const string ResultCache = "cache";

        private const string ServiceTag = "service";
        private const string ResultTag = "result";
        private const string MethodTag = "method";
        private const string AddressTag = "address";

        /// <summary>
        /// Used instead of the names asked by the callers that nobody has registered. Otherwise a caller
        /// could create any number of time series.
        /// </summary>
        private const string UnknownService = "(unknown)";

        private static readonly string[] States = { "available", "disabled", "starting", "unhealthy", "offline" };

        private static readonly Meter Shared = CreateMeter();

        private static readonly Counter<long> Registrations = Shared.CreateCounter<long>(
            ServerRegistrations, "{registration}", "Registrations received by the server.");

        private static readonly Counter<long> Expirations = Shared.CreateCounter<long>(
            ServerExpirations, "{instance}", "Instances marked as offline because they stopped registering.");

        private static readonly Counter<long> RejectedCalls = Shared.CreateCounter<long>(
            ServerRejectedCalls, "{call}", "Calls rejected because of the api key.");

        private static readonly Counter<long> Lookups = Shared.CreateCounter<long>(
            ServerLookups, "{lookup}", "Searches attended by the server.");

        private static readonly Histogram<double> LookupDuration = Shared.CreateHistogram<double>(
            ServerLookupDuration, "s", "Time the server needs to attend a search.");

        private static readonly Counter<long> Assignments = Shared.CreateCounter<long>(
            ServerAssignments, "{assignment}", "Times each instance was chosen by the load balancer.");

        private static readonly Counter<long> Connections = Shared.CreateCounter<long>(
            ClientConnections, "{connection}", "Times the client got connected.");

        private static readonly Counter<long> ClientRegistered = Shared.CreateCounter<long>(
            ClientRegistrations, "{registration}", "Registrations sent by the client.");

        private static readonly Histogram<double> ClientDuration = Shared.CreateHistogram<double>(
            ClientLookupDuration, "s", "Time the client waits for a search.");

        private static readonly Counter<long> UnreachableCount = Shared.CreateCounter<long>(
            ClientUnreachable, "{instance}", "Times the client set an instance aside because it could not connect to it.");

        /// <summary>
        /// Publishes the number of instances until the returned meter is disposed.
        /// </summary>
        internal static Meter ObserveInstances(Func<IEnumerable<ServiceModel>> instances)
        {
            var meter = CreateMeter();
            meter.CreateObservableGauge(ServerInstances, () => CountInstances(instances()), "{instance}", "Registered instances.");
            meter.CreateObservableGauge(
                ServerConnectionProblems, () => CountProblems(instances()), "{caller}", "Callers that cannot connect to an instance.");
            return meter;
        }

        /// <summary>
        /// Publishes whether a client is connected until the returned meter is disposed.
        /// </summary>
        internal static Meter ObserveConnection(Func<string> service, Func<bool> connected)
        {
            var meter = CreateMeter();
            meter.CreateObservableGauge(
                ClientConnected,
                () => new Measurement<int>(connected() ? 1 : 0, Tag(ServiceTag, service())),
                "{connection}",
                "1 while the client is registered in a server.");
            return meter;
        }

        internal static void ServerRegistered(string service, string result) =>
            Registrations.Add(1, Tag(ServiceTag, service), Tag(ResultTag, result));

        internal static void Expired(string service) => Expirations.Add(1, Tag(ServiceTag, service));

        internal static void Rejected(string method) => RejectedCalls.Add(1, Tag(MethodTag, method));

        /// <summary>
        /// Records a search attended by the server.
        /// </summary>
        /// <param name="method">gRPC method.</param>
        /// <param name="asked">Name asked by the caller.</param>
        /// <param name="found">One of the instances found, if any.</param>
        /// <param name="registered">All the registered instances.</param>
        /// <param name="failed">True if the search threw an exception.</param>
        /// <param name="start">Timestamp of the beginning of the search.</param>
        internal static void LookedUp(
            string method, string asked, ServiceModel found, ConcurrentDictionary<string, ServiceModel> registered, bool failed, long start)
        {
            LookupDuration.Record(SecondsSince(start), Tag(MethodTag, method));

            if (!Lookups.Enabled)
                return;

            // The list is only read when there is nothing available, and without its Values property, which copies it.
            var service = (found ?? registered?.FirstOrDefault(
                n => string.Equals(n.Value.ServiceName, asked, StringComparison.OrdinalIgnoreCase)).Value)?.ServiceName ?? UnknownService;
            var result = failed ? ResultError : found == null ? ResultNoInstance : ResultOk;

            Lookups.Add(1, Tag(MethodTag, method), Tag(ServiceTag, service), Tag(ResultTag, result));
        }

        internal static void Assigned(ServiceModel instance, string strategy)
        {
            if (Assignments.Enabled)
            {
                Assignments.Add(
                    1,
                    Tag(ServiceTag, instance.ServiceName),
                    Tag(AddressTag, instance.Address + ":" + instance.Port),
                    Tag("strategy", strategy));
            }
        }

        internal static void SetAside(ServiceDto service) =>
            UnreachableCount.Add(1, Tag(ServiceTag, service.ServiceName), Tag(AddressTag, service.ServiceHost + ":" + service.ServicePort));

        internal static void ClientGotConnected(string service) => Connections.Add(1, Tag(ServiceTag, service));

        internal static void ClientSentRegistration(string service, string result) =>
            ClientRegistered.Add(1, Tag(ServiceTag, service), Tag(ResultTag, result));

        internal static void ClientLookedUp(string method, string result, long start) =>
            ClientDuration.Record(SecondsSince(start), Tag(MethodTag, method), Tag(ResultTag, result));

        private static Meter CreateMeter() =>
            new Meter(MeterName, typeof(DiscoveryMetrics).Assembly.GetName().Version.ToString(3));

        private static KeyValuePair<string, object> Tag(string name, string value) =>
            new KeyValuePair<string, object>(name, value ?? string.Empty);

        private static double SecondsSince(long start) =>
            (Stopwatch.GetTimestamp() - start) / (double)Stopwatch.Frequency;

        /// <summary>
        /// Every service reports all the states, also with zero instances, so alerts can compare with zero.
        /// </summary>
        private static IEnumerable<Measurement<int>> CountInstances(IEnumerable<ServiceModel> instances) =>
            (instances ?? Enumerable.Empty<ServiceModel>())
            .GroupBy(n => n.ServiceName ?? string.Empty)
            .SelectMany(service =>
            {
                var counts = service.ToLookup(StateOf);
                return States.Select(state => new Measurement<int>(
                    counts[state].Count(), Tag(ServiceTag, service.Key), Tag("state", state)));
            })
            .ToList();

        /// <summary>
        /// Number of instances of each calling service that cannot connect to an instance.
        /// </summary>
        private static IEnumerable<Measurement<int>> CountProblems(IEnumerable<ServiceModel> instances) =>
            ConnectionProblem.Find(instances)
                .GroupBy(n => (Caller: n.Caller.ServiceName, n.Target))
                .Select(n => new Measurement<int>(
                    n.Count(),
                    Tag("caller", n.Key.Caller),
                    Tag(ServiceTag, n.Key.Target.ServiceName),
                    Tag(AddressTag, n.Key.Target.Address + ":" + n.Key.Target.Port)))
                .ToList();

        private static string StateOf(ServiceModel instance)
        {
            if (instance.HealthState == EnumServiceHealth.Offline)
                return "offline";

            if (!instance.Enabled)
                return "disabled";

            switch (instance.HealthState)
            {
                case EnumServiceHealth.Healthy:
                    return "available";
                case EnumServiceHealth.Starting:
                    return "starting";
                default:
                    return "unhealthy";
            }
        }
    }
}
