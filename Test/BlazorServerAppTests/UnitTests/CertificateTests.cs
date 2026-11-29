using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;

namespace BlazorServerAppTests.UnitTests
{
    public class CertificateTests
    {
        public class ExportPrivateKey
        {
            [Theory]
            [InlineData(1024)]
            [InlineData(2048)]
            [InlineData(4096)]
            public void WhenKeyIsExportableThenPemHoldsTheSameKey(int keySize)
            {
                // Loaded from a pfx, as in production: on Windows such a key only allows encrypted export.
                using var certificate = X509CertificateLoader.LoadPkcs12(
                    TestCertificates.CreatePfx(keySize), TestCertificates.Password,
                    X509KeyStorageFlags.UserKeySet | X509KeyStorageFlags.Exportable);
                using var imported = RSA.Create();

                var pem = certificate.ExportX509PrivateRsaKey();
                imported.ImportFromPem(pem);

                Assert.StartsWith("-----BEGIN RSA PRIVATE KEY-----", pem);
                Assert.All(pem.Split('\n'), line => Assert.True(line.TrimEnd().Length <= 64, line));
                Assert.Equal(keySize, imported.KeySize);

                var data = "data"u8.ToArray();
                var signature = imported.SignData(data, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
                using var publicKey = certificate.GetRSAPublicKey()!;
                Assert.True(publicKey.VerifyData(data, signature, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1));
            }

            [Fact]
            public void WhenThereIsNoPrivateKeyThenNotSupported()
            {
                using var withKey = TestCertificates.CreateRsa();
                using var publicOnly = X509CertificateLoader.LoadCertificate(withKey.RawData);

                var error = Assert.Throws<NotSupportedException>(() => publicOnly.ExportX509PrivateRsaKey());

                Assert.Contains("does not contain a private key", error.Message);
            }

            [Fact]
            public void WhenCertificateIsNotRsaThenNotSupported()
            {
                using var certificate = TestCertificates.CreateEcdsa();

                Assert.Throws<NotSupportedException>(() => certificate.ExportX509PrivateRsaKey());
            }

            [Fact]
            public void WhenKeyIsNotExportableThenTheErrorExplainsIt()
            {
                Assert.SkipUnless(OperatingSystem.IsWindows(), "Only Windows protects keys against export.");

                using var certificate = X509CertificateLoader.LoadPkcs12(
                    TestCertificates.CreatePfx(), TestCertificates.Password, X509KeyStorageFlags.UserKeySet);

                var error = Assert.Throws<InvalidOperationException>(() => certificate.ExportX509PrivateRsaKey());

                Assert.Contains("is not exportable", error.Message);
            }
        }

        public sealed class Load : IDisposable
        {
            private readonly string _name = $"sd-unit-{Guid.NewGuid():N}";
            private readonly string _path;

            public Load()
            {
                // In the application folder, where relative paths are searched first.
                _path = Path.Combine(AppContext.BaseDirectory, _name + ".pfx");
                File.WriteAllBytes(_path, TestCertificates.CreatePfx());
            }

            [Fact]
            public void WhenPathIsRelativeThenItIsSearchedInTheApplicationFolder()
            {
                using var certificate = CertificateExporter.LoadFromFile(_name + ".pfx", TestCertificates.Password);

                Assert.True(certificate.HasPrivateKey);
            }

            [Fact]
            public void WhenFilePathIsEmptyThenTheCertificateNameIsUsed()
            {
                var options = new ServiceConfigurationOptions
                {
                    UseCertificateFile = true,
                    CertificateIssuerName = _name,
                    UseCertificateFilePassword = TestCertificates.Password
                };

                using var certificate = CertificateExporter.LoadServerCertificate(options);

                Assert.Equal("CN=unit-test", certificate.Subject);
            }

            [Fact]
            public void WhenFilePathIsSetThenItIsUsed()
            {
                var options = new ServiceConfigurationOptions
                {
                    UseCertificateFile = true,
                    CertificateFilePath = _path,
                    UseCertificateFilePassword = TestCertificates.Password
                };

                using var certificate = CertificateExporter.LoadServerCertificate(options);

                Assert.True(certificate.HasPrivateKey);
            }

            [Fact]
            public void WhenPasswordIsWrongThenItFails()
            {
                Assert.ThrowsAny<CryptographicException>(() => CertificateExporter.LoadFromFile(_path, "wrong"));
            }

            [Fact]
            public void WhenFileIsMissingThenTheErrorSaysWhereItWasSearched()
            {
                var error = Assert.Throws<InvalidOperationException>(
                    () => CertificateExporter.LoadFromFile("missing.pfx", "x"));

                Assert.Contains("missing.pfx", error.Message);
                Assert.Contains(AppContext.BaseDirectory, error.Message);
            }

            [Fact]
            public void WhenStoreHasNoMatchThenFindReturnsNull()
            {
                Assert.Null(CertificateExporter.FindCertificate(_name));
            }

            [Fact]
            public void WhenStoreHasNoMatchThenTheObsoleteCredentialsMethodThrows()
            {
#pragma warning disable CS0618 // Kept for compatibility, still has to behave as before.
                var error = Assert.Throws<ArgumentException>(
                    () => CertificateExporter.CreateSslServerCredentials(_name));
#pragma warning restore CS0618

                Assert.Contains(_name, error.Message);
            }

            [Fact]
            public void WhenStoreHasNoMatchThenTheServerCertificateIsNotLoaded()
            {
                var options = new ServiceConfigurationOptions { CertificateIssuerName = _name };

                var error = Assert.Throws<InvalidOperationException>(
                    () => CertificateExporter.LoadServerCertificate(options));

                Assert.Contains(_name, error.Message);
            }

            [Fact]
            public void WhenCertificateIsUsableThenServerCredentialsAreCreated()
            {
                using var certificate = CertificateExporter.LoadFromFile(_path, TestCertificates.Password);

                Assert.NotNull(CertificateExporter.CreateSslServerCredentials(certificate));
            }

            public void Dispose() => File.Delete(_path);
        }
    }
}
