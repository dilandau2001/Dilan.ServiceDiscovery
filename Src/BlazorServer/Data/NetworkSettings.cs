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
                options.UseSecureConnection,
                options.UseCertificateFile,
                options.CertificateIssuerName ?? string.Empty,
                options.CertificateFilePath ?? string.Empty,
                options.UseCertificateFilePassword ?? string.Empty);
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

            if (!NeedsCertificate)
                return null;

            try
            {
                using var certificate = CertificateExporter.LoadServerCertificate(new ServiceConfigurationOptions
                {
                    UseCertificateFile = UseCertificateFile,
                    CertificateIssuerName = CertificateName,
                    CertificateFilePath = CertificatePath,
                    UseCertificateFilePassword = CertificatePassword
                });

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
