// Shown in the manual, between the region marks. Compiled by the test project, so it always matches the library.
using Dilan.GrpcServiceDiscovery.Grpc;

namespace Samples.ProductionSample;

public static class Production
{
    public static object Run()
    {
        #region sample
        var options = new ClientConfigurationOptions
        {
            DiscoveryServerHost = "discovery.mycompany.com", // a name that the certificate includes
            UseSecureConnection = true,
            AllowInvalidCertificates = false,                // true only for tests
            ApiKey = Environment.GetEnvironmentVariable("DISCOVERY_API_KEY") ?? "",
            ServiceName = "Orders",
            CallbackPort = 7001
        };
        #endregion
        return options;
    }
}
