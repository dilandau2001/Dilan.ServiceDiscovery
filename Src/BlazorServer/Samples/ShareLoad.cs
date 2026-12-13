// Shown in the manual, between the region marks. Compiled by the test project, so it always matches the library.
using Dilan.GrpcServiceDiscovery.Grpc;

namespace Samples.ShareLoadSample;

public static class ShareLoad
{
    public static async Task<object> Run(ServiceDiscoveryClient client, Func<Task> AttendRequest)
    {
        #region sample
        var options = new ClientConfigurationOptions
        {
            DiscoveryServerHost = "localhost",
            UseSecureConnection = false,
            ServiceName = "Orders",
            CallbackPort = 7001,
            Weight = 3 // this machine can do three times the work of one with 1
        };

        // In the service, around each request it attends.
        // The server then knows how busy and how fast this instance is
        using (client.TrackRequest())
        {
            await AttendRequest();
        }
        #endregion
        return options;
    }
}
