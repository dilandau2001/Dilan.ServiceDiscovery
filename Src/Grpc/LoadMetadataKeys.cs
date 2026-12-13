namespace Dilan.GrpcServiceDiscovery.Grpc
{
    /// <summary>
    /// Metadata keys that the load balancing strategies read. The values use the invariant culture.
    /// ServiceDiscoveryClient fills them, other clients can send them too.
    /// </summary>
    public static class LoadMetadataKeys
    {
        /// <summary>
        /// Relative capacity of the instance, a whole number from 1 to 10000. 1 when missing.
        /// </summary>
        public const string Weight = "Weight";

        /// <summary>
        /// Requests the instance is attending right now.
        /// </summary>
        public const string ActiveRequests = "ActiveRequests";

        /// <summary>
        /// Recent average response time in milliseconds.
        /// </summary>
        public const string ResponseTimeMs = "ResponseTimeMs";

        /// <summary>
        /// CPU used by the process, in percent of the machine, such as "12.5%".
        /// </summary>
        public const string Cpu = "Cpu";

        /// <summary>
        /// Highest weight accepted.
        /// </summary>
        public const int MaxWeight = 10000;
    }
}
