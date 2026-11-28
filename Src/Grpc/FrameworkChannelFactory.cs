using System;
using System.Collections.Generic;
using System.Net.Security;
using System.Net.Sockets;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using Grpc.Core;

namespace Dilan.GrpcServiceDiscovery.Grpc
{
    /// <summary>
    /// Client channels for .NET Framework, where Grpc.Net.Client cannot use HTTP/2 with the default handler.
    /// Uses the native Grpc.Core channel instead.
    /// </summary>
    internal static class FrameworkChannelFactory
    {
        /// <summary>
        /// Creates a Grpc.Core channel to the discovery server.
        /// </summary>
        /// <param name="host">Server name or ip.</param>
        /// <param name="port">Server gRPC port.</param>
        /// <param name="secure">Use TLS.</param>
        /// <param name="allowInvalidCertificates">Trust whatever certificate the server presents.</param>
        /// <returns>The new channel.</returns>
        public static Channel Create(string host, int port, bool secure, bool allowInvalidCertificates)
        {
            if (!secure)
                return new Channel(host, port, ChannelCredentials.Insecure);

            if (!allowInvalidCertificates)
            {
                // Grpc.Core does not read the Windows stores by itself, pass it the trusted roots.
                return new Channel(host, port, new SslCredentials(ToPem(GetTrustedRoots())));
            }

            // Grpc.Core cannot skip validation, so trust exactly what the server presents right now.
            var presented = GetServerCertificates(host, port, out var serverName);
            var options = new[] { new ChannelOption("grpc.ssl_target_name_override", serverName) };

            return new Channel(host, port, new SslCredentials(ToPem(presented)), options);
        }

        /// <summary>
        /// Trusted root certificates of the user and of the machine.
        /// </summary>
        private static IEnumerable<X509Certificate2> GetTrustedRoots()
        {
            foreach (var location in new[] { StoreLocation.CurrentUser, StoreLocation.LocalMachine })
            {
                using (var store = new X509Store(StoreName.Root, location))
                {
                    store.Open(OpenFlags.ReadOnly);

                    foreach (var certificate in store.Certificates)
                    {
                        yield return certificate;
                    }
                }
            }
        }

        /// <summary>
        /// Opens a TLS connection only to read the certificate chain presented by the server.
        /// </summary>
        /// <param name="host">Server name or ip.</param>
        /// <param name="port">Server port.</param>
        /// <param name="serverName">Name the certificate was issued for.</param>
        /// <returns>The presented chain.</returns>
        private static IEnumerable<X509Certificate2> GetServerCertificates(string host, int port, out string serverName)
        {
            var certificates = new List<X509Certificate2>();
            string name = null;

            try
            {
                using (var tcp = new TcpClient(host, port))
                using (var ssl = new SslStream(tcp.GetStream(), false, (sender, certificate, chain, errors) =>
                       {
                           foreach (var element in chain.ChainElements)
                           {
                               certificates.Add(new X509Certificate2(element.Certificate.RawData));
                           }

                           name = new X509Certificate2(certificate).GetNameInfo(X509NameType.DnsName, false);
                           return true;
                       }))
                {
                    ssl.AuthenticateAsClient(host);
                }
            }
            catch (Exception e) when (certificates.Count > 0)
            {
                // The certificate was already received, a later handshake failure does not matter.
                Console.WriteLine(e.Message);
            }

            serverName = name ?? host;
            return certificates;
        }

        /// <summary>
        /// Concatenates certificates in PEM format.
        /// </summary>
        private static string ToPem(IEnumerable<X509Certificate2> certificates)
        {
            var builder = new StringBuilder();

            foreach (var certificate in certificates)
            {
                builder.AppendLine("-----BEGIN CERTIFICATE-----");
                builder.AppendLine(Convert.ToBase64String(certificate.RawData, Base64FormattingOptions.InsertLineBreaks));
                builder.AppendLine("-----END CERTIFICATE-----");
            }

            return builder.ToString();
        }
    }
}
