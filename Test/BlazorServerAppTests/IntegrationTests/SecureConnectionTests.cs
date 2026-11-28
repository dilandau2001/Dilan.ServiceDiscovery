using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;

namespace BlazorServerAppTests.IntegrationTests
{
    public sealed class SecureConnectionTests : IDisposable
    {
        private const string Password = "test-password";
        private readonly string _pfxPath = Path.Combine(Path.GetTempPath(), $"sd-test-{Guid.NewGuid():N}.pfx");
        private readonly XUnitLoggerProvider _loggerProvider;

        public SecureConnectionTests(ITestOutputHelper testOutputHelper)
        {
            _loggerProvider = new XUnitLoggerProvider(testOutputHelper);

            using var rsa = RSA.Create(2048);
            var request = new CertificateRequest("CN=localhost", rsa, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
            using var certificate = request.CreateSelfSigned(DateTimeOffset.Now.AddDays(-1), DateTimeOffset.Now.AddDays(1));
            File.WriteAllBytes(_pfxPath, certificate.Export(X509ContentType.Pfx, Password));
        }

        [Fact]
        public void WhenExportingPrivateKeyThenItCanBeImportedBack()
        {
            using var certificate = CertificateExporter.LoadFromFile(_pfxPath, Password);
            using var imported = RSA.Create();

            imported.ImportFromPem(certificate.ExportX509PrivateRsaKey());

            Assert.Equal(
                certificate.GetRSAPublicKey()!.ExportRSAPublicKey(),
                imported.ExportRSAPublicKey());
        }

        [Theory]
        [InlineData(true, ServiceDiscoveryClient.States.Connected)]
        [InlineData(false, ServiceDiscoveryClient.States.Connecting)]
        public async Task UntrustedCertificateIsAcceptedOnlyWhenAllowed(bool allowInvalid, ServiceDiscoveryClient.States expected)
        {
            var options = new ServiceConfigurationOptions
            {
                Port = StaticHelpers.GetAvailablePort(7100),
                EnableAutoDiscover = false,
                UseSecureConnection = true,
                UseCertificateFile = true,
                CertificateFilePath = _pfxPath,
                UseCertificateFilePassword = Password
            };
            var multicast = new MulticastClient(_loggerProvider.CreateLogger<MulticastClient>());
            using var server = new ServiceDiscoveryServer(
                _loggerProvider.CreateLogger<ServiceDiscoveryServer>(), new ServerManagerLogic(options), options, multicast);
            server.Start();

            using var client = new ServiceDiscoveryClient(
                _loggerProvider.CreateLogger<ServiceDiscoveryClient>(),
                new ClientConfigurationOptions
                {
                    DiscoveryServerHost = "localhost",
                    Port = options.Port,
                    UseSecureConnection = true,
                    AllowInvalidCertificates = allowInvalid
                },
                multicast,
                new List<IMetadataProvider>());

            await client.Start();

            Assert.Equal(expected, client.State);
            await client.Stop();
        }

        [Fact]
        public void WhenCertificateIsMissingThenServerDoesNotStartInsecure()
        {
            var options = new ServiceConfigurationOptions
            {
                UseSecureConnection = true,
                UseCertificateFile = true,
                CertificateFilePath = "does-not-exist.pfx",
                EnableAutoDiscover = false
            };
            using var server = new ServiceDiscoveryServer(
                _loggerProvider.CreateLogger<ServiceDiscoveryServer>(),
                new ServerManagerLogic(options),
                options,
                new MulticastClient(_loggerProvider.CreateLogger<MulticastClient>()));

            Assert.Throws<InvalidOperationException>(() => server.Start());
        }

        public void Dispose() => File.Delete(_pfxPath);
    }
}
