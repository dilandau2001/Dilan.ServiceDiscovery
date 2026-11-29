using System.Net;
using System.Net.Sockets;
using Google.Protobuf.Collections;

namespace BlazorServerAppTests.UnitTests
{
    public class ModelAndHelpersTests
    {
        public class Model
        {
            [Fact]
            public void WhenAValueChangesThenTheModelIsDirtyOnlyOnce()
            {
                var now = DateTimeOffset.Now;
                var sut = new ServiceModel();
                Action[] changes =
                {
                    () => sut.Id = "id",
                    () => sut.ServiceName = "name",
                    () => sut.Port = 1,
                    () => sut.Address = "host",
                    () => sut.HealthState = EnumServiceHealth.Healthy,
                    () => sut.StartTime = now,
                    () => sut.LastRefreshTime = now,
                    () => sut.TimeoutTime = now,
                    () => sut.Enabled = false,
                    () => sut.Scope = "scope",
                    () => sut.Principal = true,
                    () => sut.Metadata = new Dictionary<string, string>()
                };

                foreach (var change in changes)
                {
                    sut.Dirty = false;
                    change();
                    Assert.True(sut.Dirty);

                    // The metadata change creates a new dictionary each time, the rest set the same value.
                    if (change == changes[^1])
                        continue;

                    sut.Dirty = false;
                    change();
                    Assert.False(sut.Dirty);
                }

                Assert.Equal(now, sut.StartTime);
                Assert.Equal(now, sut.LastRefreshTime);
                Assert.Equal(now, sut.TimeoutTime);
            }

            [Fact]
            public void WhenMetadataIsTheSameThenTheModelIsNotDirty()
            {
                var sut = new ServiceModel();
                sut.UpdateMetadata(new MapField<string, string> { { "a", "1" } });
                var first = sut.Metadata;
                sut.Dirty = false;

                sut.UpdateMetadata(new MapField<string, string> { { "a", "1" } });

                Assert.False(sut.Dirty);
                Assert.Same(first, sut.Metadata);
            }

            [Theory]
            [InlineData("a", "2")]
            [InlineData("b", "1")]
            public void WhenMetadataChangesThenItIsReplaced(string key, string value)
            {
                var sut = new ServiceModel();
                sut.UpdateMetadata(new MapField<string, string> { { "a", "1" } });
                var first = sut.Metadata;
                sut.Dirty = false;

                sut.UpdateMetadata(new MapField<string, string> { { key, value } });

                Assert.True(sut.Dirty);
                Assert.NotSame(first, sut.Metadata);
                Assert.Equal(value, sut.Metadata[key]);
                Assert.Equal("1", first["a"]);
            }

            [Fact]
            public void WhenConvertedToDtoThenAllValuesAreCopied()
            {
                var sut = new ServiceModel
                {
                    Id = "id",
                    ServiceName = "name",
                    Address = "host",
                    Port = 12,
                    Scope = "scope",
                    HealthState = EnumServiceHealth.Unhealthy,
                    Principal = true,
                    Metadata = new Dictionary<string, string> { { "a", "1" } }
                };

                var dto = sut.ToServiceDto();

                Assert.Equal("name", dto.ServiceName);
                Assert.Equal("host", dto.ServiceHost);
                Assert.Equal(12, dto.ServicePort);
                Assert.Equal("scope", dto.Scope);
                Assert.Equal(EnumServiceHealth.Unhealthy, dto.HealthState);
                Assert.True(dto.Principal);
                Assert.Equal("1", dto.Metadata["a"]);
                Assert.Equal("name_scope", sut.TokenPassingGroupName);
                Assert.Equal("[id, Enabled=True, Principal=True]", sut.ToString());
            }
        }

        public class Options
        {
            [Fact]
            public void ClientAndServerDefaultsAreCompatible()
            {
                var client = new ClientConfigurationOptions();
                var server = new ServiceConfigurationOptions();

                Assert.Equal(server.Port, client.Port);
                Assert.Equal(server.AutoDiscoverPort, client.AutoDiscoverPort);
                Assert.Equal(server.AutoDiscoverMulticastGroup, client.AutoDiscoverMulticastGroup);
                Assert.Equal(server.UseSecureConnection, client.UseSecureConnection);
                Assert.False(client.AllowInvalidCertificates);
                Assert.Empty(client.ApiKey);
                Assert.Empty(server.ApiKey);
                Assert.True(server.TimeOutInSeconds > server.RefreshTimeInSeconds);
            }
        }

        public class SystemMetadata
        {
            [Fact]
            public void ProcessInformationIsReported()
            {
                var sut = new SystemInfoMetadataProvider();

                var metadata = sut.GetMetadata();

                Assert.Equal(Environment.MachineName, metadata["MachineName"]);
                Assert.Equal(Environment.UserName, metadata["UserName"]);
                Assert.NotEmpty(metadata["ProcessName"]);
                Assert.NotEmpty(metadata["StartTime"]);
                Assert.NotEmpty(metadata["MemoryMb"]);
                Assert.EndsWith("%", metadata["Cpu"]);
            }
        }

        public class Network
        {
            [Fact]
            public void WhenPortIsOutOfRangeThenItThrows()
            {
                Assert.Throws<ArgumentException>(() => StaticHelpers.GetAvailablePort(ushort.MaxValue + 1));
            }

            [Fact]
            public void WhenPortIsBusyThenAnotherOneIsReturned()
            {
                using var listener = new TcpListener(IPAddress.Loopback, 0);
                listener.Start();
                var busy = ((IPEndPoint)listener.LocalEndpoint).Port;

                var free = StaticHelpers.GetAvailablePort(busy);

                Assert.NotEqual(busy, free);
            }

            [Fact]
            public void LocalAddressesAreIpV4()
            {
                var main = StaticHelpers.GetLocalIpAddress();
                var all = StaticHelpers.GetAllLocalIpAddress().Concat(StaticHelpers.GetAllLocalIPv4()).ToList();

                if (main.Length > 0)
                    all.Add(main);

                Assert.All(all, n => Assert.Equal(AddressFamily.InterNetwork, IPAddress.Parse(n).AddressFamily));
                Assert.All(StaticHelpers.GetAllLocalIpAddress(), n => Assert.False(IPAddress.IsLoopback(IPAddress.Parse(n))));
            }
        }
    }
}
