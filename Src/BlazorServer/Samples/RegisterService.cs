// Shown in the manual, between the region marks. Compiled by the test project, so it always matches the library.
using Dilan.GrpcServiceDiscovery.Grpc;

namespace Samples.RegisterServiceSample;

public static class RegisterService
{
    public static async Task Run()
    {
        #region sample
        var client = new ServiceDiscoveryClient(
            new ConsoleLogger<ServiceDiscoveryClient>(),
            new ClientConfigurationOptions
            {
                DiscoveryServerHost = "localhost", // machine of the discovery server
                Port = 6000,
                UseSecureConnection = false,       // must match the server
                ServiceName = "Orders",
                CallbackPort = 7001                // port where Orders listens
            },
            new MulticastClient(new ConsoleLogger<MulticastClient>()),
            new[] { new SystemInfoMetadataProvider() });

        await client.Start(); // from now on it registers by itself

        Console.WriteLine("Press Enter to stop");
        Console.ReadLine();

        await client.Stop();  // nobody receives this instance anymore
        #endregion
    }
}
