// Shown in the manual, between the region marks. Compiled by the test project, so it always matches the library.
using Dilan.GrpcServiceDiscovery.Grpc;

namespace Samples.WindowsServiceSample;

#region sample
public class OrdersService : ServiceBase
{
    private readonly ServiceDiscoveryClient _client = new ServiceDiscoveryClient(
        new ConsoleLogger<ServiceDiscoveryClient>(),
        new ClientConfigurationOptions
        {
            DiscoveryServerHost = "localhost",
            UseSecureConnection = false,
            ServiceName = "Orders",
            CallbackPort = 7001
        },
        new MulticastClient(new ConsoleLogger<MulticastClient>()),
        new IMetadataProvider[] { new SystemInfoMetadataProvider() });

    protected override void OnStart(string[] args)
    {
        // Without waiting: Windows expects a quick answer
        Task.Run(() => _client.Start());
    }

    protected override void OnStop()
    {
        // Says goodbye to the server and frees everything
        _client.Dispose();
    }
}
#endregion

/// <summary>
/// Only to compile the sample. The real one is System.ServiceProcess.ServiceBase.
/// </summary>
public abstract class ServiceBase
{
    protected abstract void OnStart(string[] args);

    protected abstract void OnStop();
}
