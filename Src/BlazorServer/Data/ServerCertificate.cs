using System.Net;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using Dilan.GrpcServiceDiscovery.Grpc;

namespace Dilan.GrpcServiceDiscovery.BlazorServer.Data
{
    /// <summary>
    /// Certificate of the web and gRPC. When there is none, the server creates its own, so it can always start
    /// and be configured from the web.
    /// </summary>
    public static class ServerCertificate
    {
        /// <summary>
        /// File of the certificate created by the server, in the settings folder.
        /// </summary>
        public const string GeneratedFileName = "generated.pfx";

        private const string UploadedPrefix = "uploaded-";

        // Renewed before it expires, when the server starts.
        private static readonly TimeSpan RenewBefore = TimeSpan.FromDays(30);

        /// <summary>
        /// True when nobody has provided a certificate: no file is configured and the store has none with that name.
        /// </summary>
        /// <exception cref="InvalidOperationException">There is one in the store but it cannot be used.</exception>
        public static bool IsMissing(NetworkSettings network)
        {
            if (network.UseCertificateFile)
                return false;

            if (string.IsNullOrWhiteSpace(network.CertificateName))
                return true;

            using var certificate = CertificateExporter.FindCertificate(network.CertificateName);
            return certificate == null;
        }

        /// <summary>
        /// Loads the configured certificate, or the one created by the server if it is missing.
        /// </summary>
        /// <exception cref="InvalidOperationException">The configured certificate cannot be used.</exception>
        public static X509Certificate2 Load(NetworkSettings network, string folder) =>
            IsMissing(network)
                ? LoadOrCreate(folder)
                : CertificateExporter.LoadServerCertificate(new ServiceConfigurationOptions
                {
                    UseCertificateFile = network.UseCertificateFile,
                    CertificateIssuerName = network.CertificateName,
                    CertificateFilePath = network.CertificatePath,
                    UseCertificateFilePassword = network.CertificatePassword
                });

        /// <summary>
        /// Loads the certificate created in a previous start, or creates it.
        /// </summary>
        public static X509Certificate2 LoadOrCreate(string folder)
        {
            var path = Path.GetFullPath(Path.Combine(folder, GeneratedFileName));

            if (File.Exists(path))
            {
                try
                {
                    var saved = CertificateExporter.LoadFromFile(path, string.Empty);

                    if (saved.NotAfter > DateTime.Now + RenewBefore)
                        return saved;

                    saved.Dispose();
                }
                catch (CryptographicException)
                {
                    // A damaged file is replaced.
                }
            }

            var content = Create();

            try
            {
                Write(path, content);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                // Without permission to write there will be another one in the next start.
            }

            return X509CertificateLoader.LoadPkcs12(
                content, string.Empty, X509KeyStorageFlags.UserKeySet | X509KeyStorageFlags.Exportable);
        }

        /// <summary>
        /// Saves a certificate sent from the web.
        /// </summary>
        /// <returns>Full path of the file.</returns>
        public static string SaveUploaded(string folder, byte[] content)
        {
            var path = Path.GetFullPath(Path.Combine(folder, $"{UploadedPrefix}{DateTime.UtcNow:yyyyMMddHHmmssfff}.pfx"));
            Write(path, content);
            return path;
        }

        /// <summary>
        /// Deletes the certificates sent from the web, except one.
        /// </summary>
        public static void DeleteUploadedExcept(string folder, string? path)
        {
            if (!Directory.Exists(folder))
                return;

            foreach (var file in Directory.GetFiles(Path.GetFullPath(folder), UploadedPrefix + "*.pfx"))
            {
                if (string.Equals(file, path, StringComparison.OrdinalIgnoreCase))
                    continue;

                try
                {
                    File.Delete(file);
                }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException)
                {
                    // Not used any more, and tried again the next time.
                }
            }
        }

        private static byte[] Create()
        {
            using var key = RSA.Create(2048);
            var request = new CertificateRequest(
                "CN=Dilan.ServiceDiscovery self-signed", key, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);

            var names = new SubjectAlternativeNameBuilder();
            names.AddDnsName("localhost");
            names.AddIpAddress(IPAddress.Loopback);
            names.AddIpAddress(IPAddress.IPv6Loopback);

            // Names with characters such as '_' are not valid in a certificate.
            if (Environment.MachineName.Length > 0 &&
                Environment.MachineName.All(n => char.IsAsciiLetterOrDigit(n) || n is '-' or '.'))
            {
                names.AddDnsName(Environment.MachineName);
            }

            request.CertificateExtensions.Add(names.Build());
            request.CertificateExtensions.Add(new X509BasicConstraintsExtension(false, false, 0, true));
            request.CertificateExtensions.Add(new X509KeyUsageExtension(
                X509KeyUsageFlags.DigitalSignature | X509KeyUsageFlags.KeyEncipherment, true));
            request.CertificateExtensions.Add(new X509EnhancedKeyUsageExtension(
                new OidCollection { new Oid("1.3.6.1.5.5.7.3.1") }, false));

            using var certificate = request.CreateSelfSigned(DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddYears(2));
            return certificate.Export(X509ContentType.Pfx, string.Empty);
        }

        // Contains a private key: on Linux only the user of the server can read it.
        private static void Write(string path, byte[] content)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);

            var options = new FileStreamOptions { Mode = FileMode.Create, Access = FileAccess.Write };

            if (!OperatingSystem.IsWindows())
            {
                options.UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite;
            }

            using var file = new FileStream(path, options);
            file.Write(content);
        }
    }
}
