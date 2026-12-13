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
        /// <param name="timeout">Maximum time to read the certificate of the server.</param>
        /// <returns>The new channel.</returns>
        public static Channel Create(string host, int port, bool secure, bool allowInvalidCertificates, TimeSpan timeout)
        {
            if (!secure)
                return new Channel(host, port, ChannelCredentials.Insecure);

            // Grpc.Core neither reads the Windows stores nor can skip validation, and given several roots with the
            // same subject (a renewed certificate) it may pick the wrong one. So Windows decides: read what the
            // server presents, validate it if required, and trust exactly that chain.
            var presented = GetServerCertificates(host, port, timeout, out var serverName, out var errors);

            if (!allowInvalidCertificates)
            {
                if (errors != SslPolicyErrors.None)
                    throw new InvalidOperationException($"Invalid certificate of {host}:{port}: {errors}");

                return new Channel(host, port, new SslCredentials(ToPem(presented)));
            }

            // The name may not match, check against the name the certificate was issued for.
            var options = new[] { new ChannelOption("grpc.ssl_target_name_override", serverName) };

            return new Channel(host, port, new SslCredentials(ToPem(presented)), options);
        }

        /// <summary>
        /// Opens a TLS connection only to read the certificate chain presented by the server.
        /// </summary>
        /// <param name="host">Server name or ip.</param>
        /// <param name="port">Server port.</param>
        /// <param name="timeout">Maximum time of each step.</param>
        /// <param name="serverName">Name the certificate was issued for.</param>
        /// <param name="errors">Result of the Windows validation, including the host name.</param>
        /// <returns>The presented chain.</returns>
        private static IEnumerable<X509Certificate2> GetServerCertificates(string host, int port, TimeSpan timeout, out string serverName,
            out SslPolicyErrors errors)
        {
            var certificates = new List<X509Certificate2>();
            string name = null;
            var result = SslPolicyErrors.RemoteCertificateNotAvailable;

            try
            {
                using (var tcp = Connect(host, port, timeout))
                using (var ssl = new SslStream(tcp.GetStream(), false, (sender, certificate, chain, policyErrors) =>
                       {
                           foreach (var element in chain.ChainElements)
                           {
                               certificates.Add(new X509Certificate2(element.Certificate.RawData));
                           }

                           name = new X509Certificate2(certificate).GetNameInfo(X509NameType.DnsName, false);
                           result = policyErrors;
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
            errors = result;
            return certificates;
        }

        /// <summary>
        /// Connects with a time limit. Without it, a server that hangs would block the client.
        /// </summary>
        private static TcpClient Connect(string host, int port, TimeSpan timeout)
        {
            var tcp = new TcpClient
            {
                ReceiveTimeout = (int)timeout.TotalMilliseconds,
                SendTimeout = (int)timeout.TotalMilliseconds
            };

            try
            {
                var connecting = tcp.BeginConnect(host, port, null, null);

                if (!connecting.AsyncWaitHandle.WaitOne(timeout))
                    throw new TimeoutException($"{host}:{port} does not answer.");

                tcp.EndConnect(connecting);
                return tcp;
            }
            catch
            {
                tcp.Close();
                throw;
            }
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
