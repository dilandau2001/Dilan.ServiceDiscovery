using System;

namespace Dilan.GrpcServiceDiscovery.Grpc
{
    /// <summary>
    /// CallService could not connect to any instance of a service.
    /// </summary>
    public sealed class ServiceUnreachableException : Exception
    {
        /// <summary>
        /// Creates the exception.
        /// </summary>
        /// <param name="serviceName">Service that was called.</param>
        /// <param name="message">What happened.</param>
        /// <param name="innerException">Error of the last attempt, null if there was no instance to try.</param>
        public ServiceUnreachableException(string serviceName, string message, Exception innerException)
            : base(message, innerException)
        {
            ServiceName = serviceName;
        }

        /// <summary>
        /// Service that was called.
        /// </summary>
        public string ServiceName { get; }
    }
}
