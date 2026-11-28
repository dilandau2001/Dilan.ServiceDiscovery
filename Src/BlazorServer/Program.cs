using Dilan.GrpcServiceDiscovery.BlazorServer.Components;
using Dilan.GrpcServiceDiscovery.BlazorServer.Data;
using Dilan.GrpcServiceDiscovery.Grpc;

var builder = WebApplication.CreateBuilder(args);

// Read the configuration from the builder so environment variables can override appsettings (needed for Docker).
var options = new ServiceConfigurationOptions();
builder.Configuration
    .GetSection(nameof(ServiceConfigurationOptions))
    .Bind(options);

var httpPort = builder.Configuration.GetValue("HttpPort", 5294);

// HttpsPort = 0 disables https for the web.
var httpsPort = builder.Configuration.GetValue("HttpsPort", 5295);

// Configure logger
builder.Logging.AddConsole();

// Add services to the container.
builder.Services.AddRazorComponents().AddInteractiveServerComponents();
var authentication = builder.AddWebAuthentication();
builder.Services.AddSingleton<ServiceDiscoveryServer>();
builder.Services.AddSingleton(options);
builder.Services.AddSingleton<IServerManagerLogic, ServerManagerLogic>();
builder.Services.AddSingleton<ServiceDiscoveryService>();
builder.Services.AddSingleton<IMulticastClient, MulticastClient>();

if (httpsPort > 0)
{
    builder.Services.AddHttpsRedirection(o => o.HttpsPort = httpsPort);
}

builder.WebHost.ConfigureKestrel(opt =>
{
    opt.ListenAnyIP(httpPort);

    if (httpsPort > 0)
    {
        // Same certificate as the gRPC server (file or certificate store).
        var certificate = CertificateExporter.LoadServerCertificate(options);
        opt.ListenAnyIP(httpsPort, listenOptions => listenOptions.UseHttps(certificate));
    }
});

// Build container
var app = builder.Build();

// Start the server
var server = app.Services.GetRequiredService<ServiceDiscoveryServer>();
server.Start();

// Configure the HTTP request pipeline.
Console.WriteLine("Environment is Developement = " + app.Environment.IsDevelopment());

if (!app.Environment.IsDevelopment())
{
    app.UseExceptionHandler("/Error");

    // The default HSTS value is 30 days. You may want to change this for production scenarios, see https://aka.ms/aspnetcore-hsts.
    app.UseHsts();
}

// All other configurations.
if (httpsPort > 0)
{
    app.UseHttpsRedirection();
}

if (authentication.Enabled)
{
    app.UseAuthentication();
    app.UseAuthorization();
}

app.UseAntiforgery();
app.MapStaticAssets();

var pages = app.MapRazorComponents<App>().AddInteractiveServerRenderMode();

if (authentication.Enabled)
{
    pages.RequireAuthorization();
    app.MapWebAuthentication(authentication);

    if (httpsPort <= 0)
    {
        app.Logger.LogWarning("Web authentication without https: the password travels in clear text.");
    }
}

app.Run();
