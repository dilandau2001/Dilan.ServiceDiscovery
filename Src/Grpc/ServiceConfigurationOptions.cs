using System;
using System.Collections.Generic;

namespace Dilan.GrpcServiceDiscovery.Grpc
{
    /// <summary>
    /// Service configuration parameters.
    /// </summary>
    public class ServiceConfigurationOptions
    {
        /// <summary>
        /// Gets or sets the listening port for the server.
        /// <remarks>By default is 6000</remarks>
        /// </summary>
        public int Port { get; set; } = 6000;

        /// <summary>
        /// Gets or sets the refresh time passed to clients.
        /// This is the time the server will communicate the clients they have to refresh its status.
        /// <remarks>By default is 1 second</remarks>
        /// </summary>
        public int RefreshTimeInSeconds { get; set; } = 1;

        /// <summary>
        /// Gets or sets the time out in seconds.
        /// This is the time the server will wait for incoming registrations.
        /// If a client service fails to register in less than this time then the service is configured to offline.
        /// Note this time should be higher than the refresh time so the clients have plenty of time to even miss a few messages.
        /// </summary>
        public int TimeOutInSeconds { get; set; } = 5;

        /// <summary>
        /// Time in milliseconds for the timer that is checking if there are any service time out.
        /// </summary>
        public int TimeOutCheckingTimeMs { get; set; } = 1000;

        /// <summary>
        /// Enables auto discovery.
        /// If enabled the server will be sending a multicast messages to the AutoDiscoverMulticastGroup,
        /// with a frequency in seconds of AutoDiscoverFreq and to the port AutoDiscoverPort.
        /// Clients can capture this message to retrieve discovery service ip and port.
        /// </summary>
        public bool EnableAutoDiscover { get; set; } = true;

        /// <summary>
        /// Auto discovery multicast group.
        /// </summary>
        public string AutoDiscoverMulticastGroup { get; set; } = "224.0.0.100";

        /// <summary>
        /// Auto discovery multicast port.
        /// </summary>
        public int AutoDiscoverPort { get; set; } = 5478;

        /// <summary>
        /// Auto discovery send data frequency.
        /// </summary>
        public int AutoDiscoverFreq { get; set; } = 5;

        /// <summary>
        /// Gets or sets a value indicating whether [use secure connection].
        /// If secure connection is true and certificate name is found in the machine.
        /// </summary>
        /// <value>
        ///   <c>true</c> if [use secure connection]; otherwise, <c>false</c>.
        /// </value>
        /// <remarks>If security is enabled you won't be able to communicate 2 full framework apps. 6-6 ok, and 6-4.8 ok, but 4.8-4.8 not ok.</remarks>
        public bool UseSecureConnection { get; set; } = false;

        /// <summary>
        /// Gets or sets the name of the certificate issuer name.
        /// </summary>
        /// <value>
        /// The name of the certificate issuer name.
        /// </value>
        public string CertificateIssuerName { get; set; } = "dilan.ServiceDiscovery";

        /// <summary>
        /// Path of the pfx file used when UseCertificateFile is true. Relative paths are searched in the
        /// application folder. If empty, CertificateIssuerName + ".pfx" is used.
        /// </summary>
        public string CertificateFilePath { get; set; } = string.Empty;

        /// <summary>
        /// Gets or sets a value indicating whether [use certificate file].
        /// If this setting is set to true and UseSecureConnection is true then the Certificate file
        /// is searched inside the application folder.
        /// If this setting is false, then the certificate is searched in the Computer certificate repository.
        /// (In windows the Manage Workstation Certificates)
        /// </summary>
        /// <value>
        ///   <c>true</c> if [user certificate file]; otherwise, <c>false</c>.
        /// </value>
        public bool UseCertificateFile { get; set; } = false;

        /// <summary>
        /// Gets or sets the use certificate file password.
        /// When UseCertificateFile is used, in order to open the certificate file name.pfx you need
        /// to pass the password in order to get the private key.
        /// </summary>
        /// <value>
        /// The use certificate file password.
        /// </value>
        public string UseCertificateFilePassword { get; set; } = string.Empty;

        /// <summary>
        /// Shared key that clients must send in order to use the server. If empty no key is required.
        /// <remarks>Use it together with UseSecureConnection, otherwise it travels in clear text.</remarks>
        /// </summary>
        public string ApiKey { get; set; } = string.Empty;

        /// <summary>
        /// Also accepted as ApiKey. To change the key without stopping the clients: put the old key here and the new one
        /// in ApiKey, update the clients, and then remove this one.
        /// </summary>
        public string PreviousApiKey { get; set; } = string.Empty;

        /// <summary>
        /// Keys of specific services, by service name. Only a client with that key can register that service, so a
        /// client with the shared ApiKey cannot impersonate it. These keys can also search services.
        /// </summary>
        public Dictionary<string, string> ServiceApiKeys { get; set; } = new Dictionary<string, string>();

        /// <summary>
        /// Seconds without news after which an offline instance is removed from the list, 0 to keep it forever.
        /// Disabled instances are always kept, otherwise they would be enabled when they come back.
        /// </summary>
        public int RemoveOfflineAfterSeconds { get; set; } = 3600;

        /// <summary>
        /// Maximum number of registered instances. New ones are rejected above it, so a faulty or malicious client
        /// cannot use all the memory.
        /// </summary>
        public int MaxInstances { get; set; } = 10000;

        /// <summary>
        /// How GetService chooses an instance when a service has no strategy of its own.
        /// </summary>
        public LoadBalancingStrategy LoadBalancingStrategy { get; set; } = LoadBalancingStrategy.RoundRobin;

        /// <summary>
        /// Backing field of LoadBalancingOverrides.
        /// </summary>
        private Dictionary<string, LoadBalancingStrategy> _loadBalancingOverrides =
            new Dictionary<string, LoadBalancingStrategy>(StringComparer.OrdinalIgnoreCase);

        /// <summary>
        /// Strategy of specific services, by service name (not case sensitive).
        /// To change it while the server runs, assign a new dictionary instead of modifying this one.
        /// </summary>
        public Dictionary<string, LoadBalancingStrategy> LoadBalancingOverrides
        {
            get => _loadBalancingOverrides;
            set => _loadBalancingOverrides = value != null && Equals(value.Comparer, StringComparer.OrdinalIgnoreCase)
                ? value
                : new Dictionary<string, LoadBalancingStrategy>(
                    value ?? new Dictionary<string, LoadBalancingStrategy>(), StringComparer.OrdinalIgnoreCase);
        }

        /// <summary>
        /// Strategy that applies to a service.
        /// </summary>
        /// <param name="serviceName">Name of the service.</param>
        public LoadBalancingStrategy GetLoadBalancingStrategy(string serviceName)
        {
            var overrides = LoadBalancingOverrides;

            return serviceName != null && overrides != null && overrides.TryGetValue(serviceName, out var strategy)
                ? strategy
                : LoadBalancingStrategy;
        }
    }
}
