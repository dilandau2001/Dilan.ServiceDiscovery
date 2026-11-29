/*
 * Most of the code of this class is either copies or highly derived
 * from several sources inside StackOverflow
 * https://stackoverflow.com/
 *
 */

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using Grpc.Core;

namespace Dilan.GrpcServiceDiscovery.Grpc
{
    /// <summary>
    /// Certificate Exporter.
    /// </summary>
    public static class CertificateExporter
    {
        /// <summary>
        /// Loads the server certificate described by the options, either from a pfx file or from the certificate stores.
        /// </summary>
        /// <param name="options">The server options.</param>
        /// <returns>A certificate with an accessible private key.</returns>
        /// <exception cref="InvalidOperationException">When there is no usable certificate.</exception>
        public static X509Certificate2 LoadServerCertificate(ServiceConfigurationOptions options)
        {
            if (options.UseCertificateFile)
            {
                var path = string.IsNullOrWhiteSpace(options.CertificateFilePath)
                    ? options.CertificateIssuerName + ".pfx"
                    : options.CertificateFilePath;

                return LoadFromFile(path, options.UseCertificateFilePassword);
            }

            return FindCertificate(options.CertificateIssuerName) ??
                   throw new InvalidOperationException(
                       $"No certificate named '{options.CertificateIssuerName}' was found in CurrentUser\\My or LocalMachine\\My.");
        }

        /// <summary>
        /// Loads a certificate and its private key from a pfx file.
        /// Relative paths are searched in the application folder first, then in the current directory.
        /// </summary>
        /// <param name="path">Path of the pfx file.</param>
        /// <param name="password">Password of the pfx file.</param>
        /// <returns></returns>
        public static X509Certificate2 LoadFromFile(string path, string password)
        {
            var fullPath = Path.Combine(AppContext.BaseDirectory, path);

            if (!File.Exists(fullPath))
                fullPath = Path.GetFullPath(path);

            if (!File.Exists(fullPath))
            {
                throw new InvalidOperationException(
                    $"Certificate file '{path}' was not found in '{AppContext.BaseDirectory}' nor in '{Directory.GetCurrentDirectory()}'. " +
                    "Note that file names are case sensitive on Linux.");
            }

            // UserKeySet: a pfx exported from the machine store asks to be imported as a machine key,
            // which requires administrator rights and fails with "Access denied".
            const X509KeyStorageFlags flags = X509KeyStorageFlags.UserKeySet | X509KeyStorageFlags.Exportable;

            return new X509Certificate2(fullPath, password, flags);
        }

        /// <summary>
        /// Finds a certificate in the Personal store of the current user and of the local machine.
        /// </summary>
        /// <param name="certificateName">Thumbprint, subject name or issuer name of the certificate.</param>
        /// <returns>
        /// The most recently issued usable certificate, or null if no certificate matches the name.
        /// Thumbprint and subject matches win over issuer matches.
        /// </returns>
        /// <exception cref="InvalidOperationException">
        /// When certificates match the name but none of them can be used.
        /// </exception>
        public static X509Certificate2 FindCertificate(string certificateName)
        {
            var exact = new List<X509Certificate2>();
            var byIssuer = new List<X509Certificate2>();

            foreach (var location in new[] { StoreLocation.CurrentUser, StoreLocation.LocalMachine })
            {
                try
                {
                    using (var store = new X509Store(StoreName.My, location))
                    {
                        store.Open(OpenFlags.ReadOnly | OpenFlags.OpenExistingOnly);

                        foreach (var certificate in store.Certificates)
                        {
                            if (string.Equals(certificate.Thumbprint, certificateName, StringComparison.OrdinalIgnoreCase) ||
                                string.Equals(certificate.GetNameInfo(X509NameType.SimpleName, false), certificateName, StringComparison.OrdinalIgnoreCase))
                            {
                                exact.Add(certificate);
                            }
                            else if (string.Equals(certificate.GetNameInfo(X509NameType.SimpleName, true), certificateName, StringComparison.OrdinalIgnoreCase))
                            {
                                byIssuer.Add(certificate);
                            }
                        }
                    }
                }
                catch (CryptographicException)
                {
                    // The store does not exist on this platform, e.g. LocalMachine\My on Linux.
                }
            }

            var candidates = exact.Any() ? exact : byIssuer;

            if (!candidates.Any())
                return null;

            var problems = new List<string>();
            X509Certificate2 notExportable = null;

            foreach (var certificate in candidates.OrderByDescending(n => n.NotBefore))
            {
                var problem = GetProblem(certificate);

                if (problem != null)
                {
                    problems.Add($"{certificate.Thumbprint}: {problem}");
                    continue;
                }

                // The gRPC server needs to export the key, prefer a copy that allows it.
                if (IsExportable(certificate))
                    return certificate;

                notExportable = notExportable ?? certificate;
            }

            // Still valid for the web server, which does not need to export the key.
            if (notExportable != null)
                return notExportable;

            throw new InvalidOperationException(
                $"Certificates named '{certificateName}' were found but none can be used. {string.Join("; ", problems)}");
        }

        /// <summary>
        /// Creates the SSL server credentials from a certificate of the Personal stores.
        /// Kept for compatibility with 1.0.2.
        /// </summary>
        /// <param name="subject">Thumbprint, subject name or issuer name, as in <see cref="FindCertificate"/>.</param>
        /// <returns></returns>
        /// <exception cref="ArgumentException">When no certificate matches the name.</exception>
        [Obsolete("Use FindCertificate or LoadServerCertificate and pass the certificate to CreateSslServerCredentials.")]
        public static SslServerCredentials CreateSslServerCredentials(string subject)
        {
            var certificate = FindCertificate(subject) ??
                              throw new ArgumentException($"No certificate matching the subject name {subject} could be found");

            return CreateSslServerCredentials(certificate);
        }

        /// <summary>
        /// Creates the SSL server credentials.
        /// </summary>
        /// <param name="certificate">The certificate.</param>
        /// <returns></returns>
        public static SslServerCredentials CreateSslServerCredentials(X509Certificate2 certificate)
        {
            KeyCertificatePair keyPair = new KeyCertificatePair(
                certificate.ExportX509CertificateAsPem(),
                certificate.ExportX509PrivateRsaKey());

            return new SslServerCredentials(new[] {keyPair});
        }

        /// <summary>
        /// True when the private key can be exported, which the Grpc.Core server needs.
        /// </summary>
        private static bool IsExportable(X509Certificate2 certificate)
        {
            try
            {
                certificate.ExportX509PrivateRsaKey();
                return true;
            }
            catch (InvalidOperationException)
            {
                return false;
            }
        }

        /// <summary>
        /// Returns why a certificate cannot be used as server certificate, or null if it can.
        /// </summary>
        private static string GetProblem(X509Certificate2 certificate)
        {
            if (DateTime.Now < certificate.NotBefore || DateTime.Now > certificate.NotAfter)
                return "expired or not valid yet";

            if (!certificate.HasPrivateKey)
                return "it has no private key";

            try
            {
                using (var rsa = certificate.GetRSAPrivateKey())
                {
                    return rsa == null ? "it is not an RSA certificate" : null;
                }
            }
            catch (CryptographicException e)
            {
                return $"the private key cannot be read by user '{Environment.UserName}' ({e.Message.Trim()})";
            }
        }

        /// <summary>
        /// Exports the X509 certificate as pem format string.
        /// </summary>
        /// <param name="certificate">The certificate.</param>
        /// <returns></returns>
        private static string ExportX509CertificateAsPem(this X509Certificate2 certificate)
        {
            StringBuilder builder = new StringBuilder();

            builder.AppendLine("-----BEGIN CERTIFICATE-----");
            AppendByteArrayAsPem(builder, certificate.Export(X509ContentType.Cert));
            builder.AppendLine("-----END CERTIFICATE-----");

            return builder.ToString();
        }

        /// <summary>
        /// Appends the byte array as pem.
        /// </summary>
        /// <param name="builder">The builder.</param>
        /// <param name="input">The input.</param>
        private static void AppendByteArrayAsPem(StringBuilder builder, byte[] input)
        {
            string base64 = Convert.ToBase64String(input);

            for (int i = 0; i < base64.Length; i += 64)
            {
                string line = base64.Substring(i, Math.Min(64, base64.Length - i));
                builder.AppendLine(line);
            }
        }
    }
}
