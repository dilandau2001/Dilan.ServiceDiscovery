using Dilan.GrpcServiceDiscovery.BlazorServer.Components;
using Dilan.GrpcServiceDiscovery.BlazorServer.Data;
using Dilan.GrpcServiceDiscovery.Grpc;
using Microsoft.AspNetCore.Server.Kestrel.Core;

var builder = WebApplication.CreateBuilder(args);

// Serve css and js also when running the exe from the build output outside Development.
// In a published application it does nothing.
builder.WebHost.UseStaticWebAssets();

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
// The discovery gRPC service is hosted by ASP.NET Core. The same instance keeps the state shown in the web.
builder.Services.AddGrpc();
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
    // One certificate (file or certificate store) for the web and gRPC. Only loaded if something needs it,
    // and it fails instead of falling back to plain text.
    var certificate = httpsPort > 0 || options.UseSecureConnection
        ? CertificateExporter.LoadServerCertificate(options)
        : null;

    opt.ListenAnyIP(httpPort);

    if (httpsPort > 0)
    {
        opt.ListenAnyIP(httpsPort, listenOptions => listenOptions.UseHttps(certificate!));
    }

    // gRPC needs HTTP/2, so it has its own port. Without TLS there is no protocol negotiation and the port
    // must be HTTP/2 only. With TLS, HTTP/1.1 is also accepted so that connections which only read the
    // certificate (.NET Framework clients allowing invalid ones) are not logged as errors.
    opt.ListenAnyIP(options.Port, listenOptions =>
    {
        if (options.UseSecureConnection)
        {
            listenOptions.Protocols = HttpProtocols.Http1AndHttp2;
            listenOptions.UseHttps(certificate!);
        }
        else
        {
            listenOptions.Protocols = HttpProtocols.Http2;
        }
    });
});

// Build container
var app = builder.Build();

// Announce the server for auto discovery. Kestrel hosts the service, so Start() is not called.
app.Services.GetRequiredService<ServiceDiscoveryServer>().StartAutoDiscovery();

if (!string.IsNullOrEmpty(options.ApiKey) && !options.UseSecureConnection)
{
    app.Logger.LogWarning("ApiKey is configured without UseSecureConnection: the key travels in clear text.");
}

// Configure the HTTP request pipeline.
Console.WriteLine("Environment is Developement = " + app.Environment.IsDevelopment());

if (!app.Environment.IsDevelopment())
{
    app.UseExceptionHandler("/Error");

    // The default HSTS value is 30 days. You may want to change this for production scenarios, see https://aka.ms/aspnetcore-hsts.
    app.UseHsts();
}

// The gRPC port serves only gRPC, and gRPC is served only there. The local port is checked because,
// unlike the Host header, the caller cannot fake it.
app.Use((context, next) =>
{
    var isGrpcPort = context.Connection.LocalPort == options.Port;
    var isGrpcCall = context.Request.Path.StartsWithSegments("/DiscoveryService.DiscoveryService");

    if (isGrpcPort == isGrpcCall)
        return next(context);

    context.Response.StatusCode = StatusCodes.Status404NotFound;
    return Task.CompletedTask;
});

// gRPC clients do not follow redirects.
if (httpsPort > 0)
{
    app.UseWhen(context => context.Connection.LocalPort != options.Port, web => web.UseHttpsRedirection());
}

if (authentication.Enabled)
{
    app.UseAuthentication();
    app.UseAuthorization();
}

app.UseAntiforgery();
app.MapStaticAssets();
app.MapGrpcService<ServiceDiscoveryServer>();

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

// Kestrel logs addresses such as http://[::]:5294, which browsers cannot open.
app.Lifetime.ApplicationStarted.Register(() =>
    app.Logger.LogInformation(
        "Open the web at {Url} (port {GrpcPort} is only for gRPC clients)",
        httpsPort > 0 ? $"https://localhost:{httpsPort}" : $"http://localhost:{httpPort}",
        options.Port));

app.Run();
