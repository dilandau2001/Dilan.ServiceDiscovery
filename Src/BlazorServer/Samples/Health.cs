// Shown in the manual, between the region marks. Compiled by the test project, so it always matches the library.
using Dilan.GrpcServiceDiscovery.Grpc;

namespace Samples.HealthSample;

public static class Health
{
    public static void Run(ServiceDiscoveryClient client, bool databaseWorks)
    {
        #region sample
        // Sent to the server in the next registration
        client.ServiceHealth = databaseWorks
            ? EnumServiceHealth.Healthy
            : EnumServiceHealth.Unhealthy;

        // Your own data, visible in the Services page
        client.ExtraData["version"] = "2.4.1";
        #endregion
    }
}
