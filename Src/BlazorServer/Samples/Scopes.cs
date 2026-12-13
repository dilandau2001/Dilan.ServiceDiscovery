// Shown in the manual, between the region marks. Compiled by the test project, so it always matches the library.
using Dilan.GrpcServiceDiscovery.Grpc;

namespace Samples.ScopesSample;

public static class Scopes
{
    public static async Task<object> Run(ServiceDiscoveryClient client)
    {
        #region sample
        var options = new ClientConfigurationOptions
        {
            DiscoveryServerHost = "localhost",
            UseSecureConnection = false,
            ServiceName = "Orders",
            CallbackPort = 7001,
            Scope = "production"
        };

        // Only the instances of that scope
        var orders = await client.GetService("Orders", "production");
        #endregion
        return (options, orders);
    }
}
