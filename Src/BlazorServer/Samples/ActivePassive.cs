// Shown in the manual, between the region marks. Compiled by the test project, so it always matches the library.
using Dilan.GrpcServiceDiscovery.Grpc;

namespace Samples.ActivePassiveSample;

public static class ActivePassive
{
    public static async Task Run(ServiceDiscoveryClient client, Func<Task> DoTheWork)
    {
        #region sample
        // In the service: work only while this instance is the principal.
        // Without an answer of the server it is not sure, so it waits
        var found = await client.FindService("Billing");

        var active = found.Ok && !found.FromCache && found.Services.Any(n =>
            n.Principal &&
            n.ServiceHost == client.Options.ServiceAddress &&
            n.ServicePort == client.Options.CallbackPort);

        if (active)
        {
            await DoTheWork();
        }
        #endregion
    }
}
