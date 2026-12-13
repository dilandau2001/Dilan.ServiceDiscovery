// Shown in the manual, between the region marks. Compiled by the test project, so it always matches the library.
using Dilan.GrpcServiceDiscovery.Grpc;

namespace Samples.CallServiceSample;

public static class CallService
{
    public static async Task<object> Run(ServiceDiscoveryClient client)
    {
        #region sample
        var http = new HttpClient { Timeout = TimeSpan.FromSeconds(5) };

        // Asks for an instance, calls it and, if it cannot connect, tries another
        string orders = await client.CallService("Orders", service =>
            http.GetStringAsync($"http://{service.ServiceHost}:{service.ServicePort}/orders"));

        // Or only ask, and make the call your way
        GetServiceResponse one = await client.GetService("Orders");
        FindServiceResponse all = await client.FindService("Orders");
        #endregion
        return (orders, one, all);
    }
}
