namespace Dilan.GrpcServiceDiscovery.BlazorServer.Data
{
    /// <summary>
    /// Configuration keys that can be changed from the web.
    /// </summary>
    public static class SettingsKeys
    {
        private const string Server = "ServiceConfigurationOptions:";

        public const string ApiKey = Server + "ApiKey";
        public const string RefreshTime = Server + "RefreshTimeInSeconds";
        public const string TimeOut = Server + "TimeOutInSeconds";
        public const string RemoveOffline = Server + "RemoveOfflineAfterSeconds";
        public const string AutoDiscover = Server + "EnableAutoDiscover";
        public const string MulticastGroup = Server + "AutoDiscoverMulticastGroup";
        public const string MulticastPort = Server + "AutoDiscoverPort";
        public const string MulticastFrequency = Server + "AutoDiscoverFreq";
        public const string LoadBalancing = Server + "LoadBalancingStrategy";

        /// <summary>
        /// Followed by a service name, the strategy of that service.
        /// </summary>
        public const string LoadBalancingOverride = Server + "LoadBalancingOverrides:";

        public const string GrpcPort = Server + "Port";
        public const string UseTls = Server + "UseSecureConnection";
        public const string UseCertificateFile = Server + "UseCertificateFile";
        public const string CertificateName = Server + "CertificateIssuerName";
        public const string CertificatePath = Server + "CertificateFilePath";
        public const string CertificatePassword = Server + "UseCertificateFilePassword";
        public const string HttpPort = "HttpPort";
        public const string HttpsPort = "HttpsPort";

        /// <summary>
        /// If gRPC uses TLS when nobody has configured it. Decided in the first start.
        /// </summary>
        public const string InitialTls = "InitialTls";

        public const string WebUserName = "WebAuthentication:UserName";
        public const string WebPassword = "WebAuthentication:Password";
        public const string WebPasswordHash = "WebAuthentication:PasswordHash";

        /// <summary>
        /// True when somebody already chose to have a login or not, so the web does not ask again.
        /// </summary>
        public const string SetupDone = "WebAuthentication:SetupDone";

        /// <summary>
        /// Port and encryption of gRPC.
        /// </summary>
        public static readonly string[] GrpcNetwork = { GrpcPort, UseTls };

        /// <summary>
        /// Ports of the web.
        /// </summary>
        public static readonly string[] WebNetwork = { HttpPort, HttpsPort };

        /// <summary>
        /// Certificate of both.
        /// </summary>
        public static readonly string[] Certificate = { UseCertificateFile, CertificateName, CertificatePath, CertificatePassword };

        /// <summary>
        /// All the settings that are only read when the server starts.
        /// </summary>
        public static readonly string[] Network = GrpcNetwork.Concat(WebNetwork).Concat(Certificate).ToArray();

        /// <summary>
        /// Values encrypted in the settings file.
        /// </summary>
        public static readonly string[] Secrets = { ApiKey, CertificatePassword };
    }
}
