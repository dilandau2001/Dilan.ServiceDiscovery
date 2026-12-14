using System.Net;
using System.Net.Sockets;
using Dilan.GrpcServiceDiscovery.Grpc;

namespace Dilan.GrpcServiceDiscovery.BlazorServer.Data
{
    /// <summary>
    /// Everything that is only read when the server starts.
    /// </summary>
    public sealed record NetworkSettings(
        int HttpPort,
        int HttpsPort,
        int GrpcPort,
        bool UseTls,
        bool UseCertificateFile,
        string CertificateName,
        string CertificatePath,
        string CertificatePassword)
    {
        /// <summary>
        /// True when the web or gRPC need a certificate.
        /// </summary>
        public bool NeedsCertificate => HttpsPort > 0 || UseTls;

        /// <summary>
        /// Reads the values from a configuration.
        /// </summary>
        public static NetworkSettings From(IConfiguration configuration)
        {
            var options = new ServiceConfigurationOptions();
            configuration.GetSection(nameof(ServiceConfigurationOptions)).Bind(options);

            return new NetworkSettings(
                configuration.GetValue(SettingsKeys.HttpPort, 5294),
                configuration.GetValue(SettingsKeys.HttpsPort, 5295),
                options.Port,
                string.IsNullOrEmpty(configuration[SettingsKeys.UseTls])
                    ? configuration.GetValue(SettingsKeys.InitialTls, true)
                    : options.UseSecureConnection,
                options.UseCertificateFile,
                options.CertificateIssuerName ?? string.Empty,
                options.CertificateFilePath ?? string.Empty,
                options.UseCertificateFilePassword ?? string.Empty);
        }

        /// <summary>
        /// Decides in the first start if gRPC uses TLS, when the configuration does not say it: only if there is a
        /// certificate, because clients would reject the one created by the server. It is saved, so encryption is never
        /// turned on or off later because a certificate appears or disappears.
        /// </summary>
        public static void DecideInitialTls(SettingsStore store)
        {
            var configuration = store.Effective();

            if (!string.IsNullOrEmpty(configuration[SettingsKeys.UseTls]) ||
                !string.IsNullOrEmpty(configuration[SettingsKeys.InitialTls]))
            {
                return;
            }

            bool tls;

            try
            {
                tls = !ServerCertificate.IsMissing(From(configuration));
            }
            catch (InvalidOperationException)
            {
                // There is one but it cannot be used, for example because it has expired. Not a reason to stop encrypting.
                tls = true;
            }

            try
            {
                store.Set(new Dictionary<string, string> { [SettingsKeys.InitialTls] = tls.ToString() });
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                // Applied in this start, and decided again in the next one.
            }
        }

        /// <summary>
        /// Returns why the server could not start with these settings, or null if it can.
        /// </summary>
        /// <param name="portsInUse">Ports already held by this process, which need no check.</param>
        public string? FindProblem(params int[] portsInUse)
        {
            var ports = new List<int> { HttpPort, GrpcPort };

            if (HttpsPort != 0)
            {
                ports.Add(HttpsPort);
            }

            if (ports.Any(n => n is < 1 or > 65535))
                return "Ports must be between 1 and 65535 (HTTPS can be 0 to disable it).";

            if (ports.Distinct().Count() != ports.Count)
                return "The HTTP, HTTPS and gRPC ports must be different.";

            foreach (var port in ports.Except(portsInUse))
            {
                if (!IsFree(port))
                    return $"Port {port} is already used by another program or not allowed.";
            }

            return NeedsCertificate ? FindCertificateProblem() : null;
        }

        /// <summary>
        /// Returns why the certificate cannot be used, or null if it can or the server creates its own.
        /// </summary>
        public string? FindCertificateProblem()
        {
            try
            {
                if (ServerCertificate.IsMissing(this))
                    return null;

                using var certificate = ServerCertificate.Load(this, string.Empty);

                return certificate.HasPrivateKey ? null : "The certificate has no private key.";
            }
            catch (Exception e)
            {
                return "The certificate cannot be used: " + e.Message;
            }
        }

        private static bool IsFree(int port)
        {
            try
            {
                using var listener = new TcpListener(IPAddress.IPv6Any, port);
                listener.Server.DualMode = true;
                listener.Server.ExclusiveAddressUse = true;
                listener.Start();
                return true;
            }
            catch (SocketException)
            {
                return false;
            }
        }
    }
}
