// Shown in the manual, between the region marks. Compiled by the test project, so it always matches the library.
using Dilan.GrpcServiceDiscovery.Grpc;
using Microsoft.AspNetCore.Builder;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;

namespace Samples.WebApplicationHostSample;

public static class WebApplicationHost
{
    public static void Run(string[] args)
    {
        #region sample
        var builder = WebApplication.CreateBuilder(args);

        builder.Services.AddSingleton(new ClientConfigurationOptions
        {
            DiscoveryServerHost = "localhost",
            UseSecureConnection = false,
            ServiceName = "Orders",
            CallbackPort = 7001
        });
        builder.Services.AddSingleton<IMulticastClient, MulticastClient>();
        builder.Services.AddSingleton<IMetadataProvider, SystemInfoMetadataProvider>();
        builder.Services.AddSingleton<ServiceDiscoveryClient>();
        builder.Services.AddHostedService<DiscoveryRegistration>();

        var app = builder.Build();
        app.MapGet("/orders", () => "the orders");
        app.Run("http://*:7001");
        #endregion
    }
}

#region sample
// Registers when the application starts and says goodbye when it stops
public sealed class DiscoveryRegistration(ServiceDiscoveryClient client) : IHostedService
{
    public Task StartAsync(CancellationToken cancellationToken) => client.Start();

    public Task StopAsync(CancellationToken cancellationToken) => client.Stop();
}
#endregion
