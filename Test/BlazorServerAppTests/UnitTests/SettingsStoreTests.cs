using Dilan.GrpcServiceDiscovery.BlazorServer.Data;
using Microsoft.Extensions.Configuration;

namespace BlazorServerAppTests.UnitTests
{
    /// <summary>
    /// Settings saved from the web by groups, as the pages do.
    /// </summary>
    public sealed class SettingsStoreTests : IDisposable
    {
        private readonly string _folder = Directory.CreateTempSubdirectory("settings-tests").FullName;

        private SettingsStore Create(params (string Key, string Value)[] locked)
        {
            var environment = Configuration(locked);
            var files = Configuration((SettingsKeys.GrpcPort, "6000"), (SettingsKeys.HttpPort, "5294"), (SettingsKeys.CertificatePassword, "from file"));
            return new SettingsStore(new ConfigurationBuilder().AddConfiguration(files).AddConfiguration(environment).Build(), environment, _folder);
        }

        private static IConfigurationRoot Configuration(params (string Key, string Value)[] values) =>
            new ConfigurationBuilder().AddInMemoryCollection(values.ToDictionary(n => n.Key, n => (string?)n.Value)).Build();

        private static Dictionary<string, string> Values(params (string Key, string Value)[] values) =>
            values.ToDictionary(n => n.Key, n => n.Value);

        [Fact]
        public void SavingAGroupKeepsTheOthers()
        {
            var store = Create();
            store.Replace(SettingsKeys.GrpcNetwork, Values((SettingsKeys.GrpcPort, "7000")));
            store.Replace(SettingsKeys.WebNetwork, Values((SettingsKeys.HttpPort, "8000")));

            Assert.Equal("7000", Create().Effective()[SettingsKeys.GrpcPort]);
            Assert.Equal("8000", Create().Effective()[SettingsKeys.HttpPort]);

            store.Replace(SettingsKeys.GrpcNetwork, Values());

            Assert.Equal("6000", Create().Effective()[SettingsKeys.GrpcPort]);
            Assert.Equal("8000", Create().Effective()[SettingsKeys.HttpPort]);
        }

        [Fact]
        public void PreviewDoesNotSave()
        {
            var store = Create();

            Assert.Equal("7000", store.Preview(SettingsKeys.GrpcNetwork, Values((SettingsKeys.GrpcPort, "7000")))[SettingsKeys.GrpcPort]);
            Assert.Equal("6000", store.Effective()[SettingsKeys.GrpcPort]);
            Assert.False(store.IsSet(SettingsKeys.Network));
        }

        [Fact]
        public void IgnoredValuesDoNotComeBackAfterSavingAnotherGroup()
        {
            Create().Replace(SettingsKeys.WebNetwork, Values((SettingsKeys.HttpPort, "99999")));
            var store = Create();
            store.Ignore(SettingsKeys.Network);

            store.Replace(SettingsKeys.GrpcNetwork, Values((SettingsKeys.GrpcPort, "7000")));

            Assert.Equal("5294", Create().Effective()[SettingsKeys.HttpPort]);
            Assert.Equal("7000", Create().Effective()[SettingsKeys.GrpcPort]);
        }

        [Fact]
        public void ThePasswordOfTheCertificateIsKeptUntilTheGroupIsRestored()
        {
            var store = Create();
            store.Replace(SettingsKeys.Certificate, Values((SettingsKeys.CertificatePath, "a.pfx"), (SettingsKeys.CertificatePassword, "secret")));
            store.Replace(SettingsKeys.Certificate, Values((SettingsKeys.CertificatePath, "b.pfx")));

            Assert.Equal("secret", Create().Effective()[SettingsKeys.CertificatePassword]);
            Assert.Equal("b.pfx", Create().Effective()[SettingsKeys.CertificatePath]);
            Assert.DoesNotContain("secret", File.ReadAllText(store.FilePath));

            store.Replace(SettingsKeys.Certificate, Values());
            Assert.Equal("from file", Create().Effective()[SettingsKeys.CertificatePassword]);
        }

        [Fact]
        public void LockedValuesCannotBeChanged()
        {
            var store = Create((SettingsKeys.GrpcPort, "6500"));
            var changes = Values((SettingsKeys.GrpcPort, "7000"), (SettingsKeys.UseTls, "True"));

            Assert.Equal("6500", store.Preview(SettingsKeys.GrpcNetwork, changes)[SettingsKeys.GrpcPort]);
            store.Replace(SettingsKeys.GrpcNetwork, changes);

            Assert.Equal("6500", store.Effective()[SettingsKeys.GrpcPort]);
            Assert.Equal("True", store.Effective()[SettingsKeys.UseTls]);
            Assert.False(store.IsSet(SettingsKeys.GrpcPort));
        }

        public void Dispose() => Directory.Delete(_folder, true);
    }
}
