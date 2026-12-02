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

        public const string WebUserName = "WebAuthentication:UserName";
        public const string WebPassword = "WebAuthentication:Password";
        public const string WebPasswordHash = "WebAuthentication:PasswordHash";

        /// <summary>
        /// Settings that are only read when the server starts.
        /// </summary>
        public static readonly string[] Network =
        {
            GrpcPort, HttpPort, HttpsPort, UseTls, UseCertificateFile, CertificateName, CertificatePath, CertificatePassword
        };

        /// <summary>
        /// Values encrypted in the settings file.
        /// </summary>
        public static readonly string[] Secrets = { ApiKey, CertificatePassword };
    }
}
