// Shown in the manual, between the region marks. Compiled by the test project, so it always matches the library.
using Dilan.GrpcServiceDiscovery.Grpc;

namespace Samples.StickySessionsSample;

public static class StickySessions
{
    public static async Task<object> Run(ServiceDiscoveryClient client, HttpClient http, string userId)
    {
        #region sample
        // The same key always gets the same instance while it is available
        var mine = await client.GetService("Carts", key: userId);

        var cart = await client.CallService("Carts", service =>
            http.GetStringAsync($"http://{service.ServiceHost}:{service.ServicePort}/carts/{userId}"), key: userId);
        #endregion
        return (mine, cart);
    }
}
