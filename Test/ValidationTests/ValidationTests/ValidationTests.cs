using BlazorServerAppTests;

namespace ValidationTests.ValidationTests
{
    public class ValidationTests
    {
        private readonly XUnitLoggerProvider _loggerProvider;

        public ValidationTests(ITestOutputHelper testOutputHelper)
        {
            _loggerProvider = new XUnitLoggerProvider(testOutputHelper);
        }

        [Fact]
        public async Task WhenServerIsRunningThenIAmAbleToResolveAvailableServices()
        {
            // Arrange
            var options = new ServiceConfigurationOptions
            {
                Port = StaticHelpers.GetAvailablePort(7300),
                EnableAutoDiscover = false
            };
            using var server = new ServiceDiscoveryServer(
                _loggerProvider.CreateLogger<ServiceDiscoveryServer>(),
                new ServerManagerLogic(options),
                options,
                new MulticastClient(_loggerProvider.CreateLogger<MulticastClient>()));
            server.Start();

            using var client = CreateClient(options.Port, "first");
            using var client2 = CreateClient(options.Port, "second");
            await client.Start();
            await client2.Start();

            // Act
            var res = await client2.FindService("first");

            // Assert
            Assert.True(res.Ok);
            Assert.Single(res.Services);
        }

        private ServiceDiscoveryClient CreateClient(int port, string name) =>
            new ServiceDiscoveryClient(
                _loggerProvider.CreateLogger<ServiceDiscoveryClient>(),
                new ClientConfigurationOptions { DiscoveryServerHost = "localhost", Port = port, ServiceName = name },
                new MulticastClient(_loggerProvider.CreateLogger<MulticastClient>()),
                new List<IMetadataProvider>());
    }
}
