/*
 * Most of the code of this class is either copies or highly derived
 * from several sources inside StackOverflow
 * https://stackoverflow.com/
 *
 */

using System;
using System.IO;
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
        /// Finds the certificate by user name in Computer Personal store.
        /// </summary>
        /// <param name="certificateSubjectDistinguishedName">Name of the certificate subject distinguished.</param>
        /// <returns>Returns the first certificate found in the personal store that matches the distinguished name.
        /// Be careful this function is not taking into account if you have several records with the same name.</returns>
        public static X509Certificate2 FindCertificate(string certificateSubjectDistinguishedName)
        {
            using (X509Store store = new X509Store(StoreName.My, StoreLocation.LocalMachine))
            {
                try
                {
                    store.Open(OpenFlags.ReadOnly);
                }
                catch (Exception e)
                {
                    Console.WriteLine(e);
                    return null;
                }
                
                X509Certificate2Collection certCollection = store.Certificates.Find(X509FindType.FindByIssuerName, certificateSubjectDistinguishedName, false);
                X509Certificate2 cert = null;
                if (certCollection.Count > 0)
                {
                    cert = certCollection[0];
                }
                else
                {
                    Console.WriteLine("Certificate not found");
                }

                store.Close();
                return cert;
            }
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
    }
}
