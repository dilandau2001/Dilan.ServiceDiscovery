// Shown in the manual, between the region marks. Compiled by the test project, so it always matches the library.
using Dilan.GrpcServiceDiscovery.Grpc;

namespace Samples.AutoDiscoverySample;

public static class AutoDiscovery
{
    public static object Run()
    {
        #region sample
        var options = new ClientConfigurationOptions
        {
            DiscoveryServerHost = "",                    // empty: wait for the announcement
            AutoDiscoverMulticastGroup = "224.0.0.100",  // the same as the server
            AutoDiscoverPort = 5478,                     // the same as the server
            UseSecureConnection = false,
            ServiceName = "Orders",
            CallbackPort = 7001
        };
        #endregion
        return options;
    }
}
