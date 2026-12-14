using System.Security.Cryptography.X509Certificates;
using Dilan.GrpcServiceDiscovery.BlazorServer.Data;
using Microsoft.Extensions.Configuration;

namespace BlazorServerAppTests.UnitTests
{
    /// <summary>
    /// A server without any configuration: it starts, and what it decides does not change later.
    /// </summary>
    public sealed class FirstStartTests : IDisposable
    {
        private readonly string _folder = Directory.CreateTempSubdirectory("first-start-tests").FullName;

        public void Dispose() => Directory.Delete(_folder, true);

        // The name of the certificate does not exist in the store of any machine.
        private SettingsStore Create(params (string Key, string Value)[] values)
        {
            var configuration = new ConfigurationBuilder()
                .AddInMemoryCollection(new Dictionary<string, string?> { [SettingsKeys.CertificateName] = "missing-" + Guid.NewGuid() })
                .AddInMemoryCollection(values.ToDictionary(n => n.Key, n => (string?)n.Value))
                .Build();
            return new SettingsStore(configuration, new ConfigurationBuilder().Build(), _folder);
        }

        private static NetworkSettings Start(SettingsStore store)
        {
            NetworkSettings.DecideInitialTls(store);
            return NetworkSettings.From(store.Effective());
        }

        [Fact]
        public void WithoutCertificateGrpcStartsWithoutTlsAndItIsNotAProblem()
        {
            var network = Start(Create());

            Assert.False(network.UseTls);
            Assert.True(network.NeedsCertificate);
            Assert.True(ServerCertificate.IsMissing(network));
            Assert.Null(network.FindCertificateProblem());
        }

        [Fact]
        public void AddingOrRemovingACertificateDoesNotChangeTls()
        {
            var path = ServerCertificate.SaveUploaded(_folder, Pfx());
            var withCertificate = new[] { (SettingsKeys.UseCertificateFile, "true"), (SettingsKeys.CertificatePath, path) };

            Assert.False(Start(Create()).UseTls);
            Assert.False(Start(Create(withCertificate)).UseTls);

            File.Delete(Path.Combine(_folder, SettingsStore.FileName));

            Assert.True(Start(Create(withCertificate)).UseTls);
            Assert.True(Start(Create()).UseTls);
        }

        [Theory]
        [InlineData("true", true)]
        [InlineData("false", false)]
        public void TheConfigurationWins(string configured, bool expected)
        {
            Start(Create());
            var store = Create((SettingsKeys.UseTls, configured));

            Assert.Equal(expected, Start(store).UseTls);
        }

        [Fact]
        public void AMissingFileIsAProblemAndIsNotReplaced()
        {
            var network = Start(Create((SettingsKeys.UseCertificateFile, "true"), (SettingsKeys.CertificatePath, "missing.pfx")));

            Assert.True(network.UseTls);
            Assert.NotNull(network.FindCertificateProblem());
            Assert.Throws<InvalidOperationException>(() => ServerCertificate.Load(network, _folder));
        }

        [Fact]
        public void TheCreatedCertificateIsKept()
        {
            using var first = ServerCertificate.LoadOrCreate(_folder);
            using var second = ServerCertificate.LoadOrCreate(_folder);

            Assert.True(first.HasPrivateKey);
            Assert.True(first.MatchesHostname("localhost"));
            Assert.True(first.MatchesHostname("127.0.0.1"));
            Assert.Equal(first.Thumbprint, second.Thumbprint);
        }

        [Fact]
        public void ADamagedCertificateIsReplaced()
        {
            var path = Path.Combine(_folder, ServerCertificate.GeneratedFileName);
            File.WriteAllText(path, "damaged");

            using var created = ServerCertificate.LoadOrCreate(_folder);
            using var saved = ServerCertificate.LoadOrCreate(_folder);

            Assert.Equal(created.Thumbprint, saved.Thumbprint);
        }

        [Fact]
        public void OnlyTheUploadedCertificateInUseIsKept()
        {
            var old = ServerCertificate.SaveUploaded(_folder, new byte[] { 1 });
            Thread.Sleep(5);
            var current = ServerCertificate.SaveUploaded(_folder, new byte[] { 2 });
            using var generated = ServerCertificate.LoadOrCreate(_folder);

            ServerCertificate.DeleteUploadedExcept(_folder, current);

            Assert.False(File.Exists(old));
            Assert.True(File.Exists(current));
            Assert.True(File.Exists(Path.Combine(_folder, ServerCertificate.GeneratedFileName)));
        }

        [Fact]
        public void TheSetupIsPendingUntilThereIsAUserOrItIsSkipped()
        {
            Assert.True(WebAuthenticationOptions.From(Create().Effective()).SetupPending);
            Assert.False(WebAuthenticationOptions.From(
                Create((SettingsKeys.WebUserName, "ana"), (SettingsKeys.WebPassword, "secret")).Effective()).SetupPending);

            Create().Set(new Dictionary<string, string> { [SettingsKeys.SetupDone] = "true" });
            var skipped = WebAuthenticationOptions.From(Create().Effective());
            Assert.False(skipped.SetupPending);
            Assert.False(skipped.Enabled);
        }

        [Fact]
        public void TheNewUserCanEnter()
        {
            Create().Set(WebAuthenticationOptions.ToSettings(" ana ", "password1"));
            var authentication = WebAuthenticationOptions.From(Create().Effective());

            Assert.True(authentication.Verify("ana", "password1"));
            Assert.False(authentication.Verify("ana", "password2"));
            Assert.DoesNotContain("password1", File.ReadAllText(Path.Combine(_folder, SettingsStore.FileName)));
        }

        [Theory]
        [InlineData("ana", "password1", "password1", true)]
        [InlineData(" ", "password1", "password1", false)]
        [InlineData("ana", "short", "short", false)]
        [InlineData("ana", "password1", "password2", false)]
        [InlineData(null, null, null, false)]
        public void UsersAreChecked(string? user, string? password, string? repeated, bool valid) =>
            Assert.Equal(valid, WebAuthenticationOptions.FindProblem(user, password, repeated) == null);

        private byte[] Pfx()
        {
            using var certificate = ServerCertificate.LoadOrCreate(Path.Combine(_folder, "other"));
            return certificate.Export(X509ContentType.Pfx, string.Empty);
        }
    }
}
