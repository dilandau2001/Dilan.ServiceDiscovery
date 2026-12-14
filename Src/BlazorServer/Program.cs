using System.Reflection;
using Dilan.GrpcServiceDiscovery.BlazorServer.Components;
using Dilan.GrpcServiceDiscovery.BlazorServer.Data;
using Dilan.GrpcServiceDiscovery.Grpc;
using Microsoft.AspNetCore.Server.Kestrel.Core;

var builder = WebApplication.CreateBuilder(args);

// Serve css and js also when running the exe from the build output outside Development.
// In a published application it does nothing.
builder.WebHost.UseStaticWebAssets();

// Settings changed from the web override the configuration files. Environment variables and arguments override both.
var defaultFolder = Path.Combine(builder.Environment.ContentRootPath, "web-settings");
var settingsFolder = builder.Configuration["SettingsFolder"];

// The first Docker image kept the settings in the default folder. Ignoring them would remove the login and the api key.
if (string.IsNullOrEmpty(settingsFolder) ||
    (!File.Exists(Path.Combine(settingsFolder, SettingsStore.FileName)) &&
     File.Exists(Path.Combine(defaultFolder, SettingsStore.FileName))))
{
    settingsFolder = defaultFolder;
}
else
{
    SettingsStore.CheckFolder(settingsFolder);
}

var store = new SettingsStore(
    builder.Configuration,
    new ConfigurationBuilder().AddEnvironmentVariables().AddCommandLine(args).Build(),
    settingsFolder);

NetworkSettings.DecideInitialTls(store);

// Safety net: if network settings saved from the web would prevent starting, ignore them so the web
// stays reachable to fix them. Security settings (api key and login) are never ignored.
var network = NetworkSettings.From(store.Effective());
string? startupProblem = null;

if (store.IsSet(SettingsKeys.Network))
{
    startupProblem = network.FindProblem();

    if (startupProblem != null)
    {
        store.Ignore(SettingsKeys.Network);
        network = NetworkSettings.From(store.Effective());
    }
}

// The effective configuration includes environment variables (Docker) and what was saved from the web.
var effective = store.Effective();
var options = new ServiceConfigurationOptions();
effective.GetSection(nameof(ServiceConfigurationOptions)).Bind(options);
options.UseSecureConnection = network.UseTls;
var authentication = WebAuthenticationOptions.From(effective);

var httpPort = network.HttpPort;

// HttpsPort = 0 disables https for the web.
var httpsPort = network.HttpsPort;

// Configure logger
builder.Logging.AddConsole();

// Add services to the container.
builder.Services.AddRazorComponents().AddInteractiveServerComponents();
builder.AddWebAuthentication(authentication, settingsFolder == defaultFolder ? null : settingsFolder);
builder.AddWebMetrics();
builder.AddWebSecurity();

// The discovery gRPC service is hosted by ASP.NET Core. The same instance keeps the state shown in the web.
builder.Services.AddGrpc(grpc => grpc.MaxReceiveMessageSize = 256 * 1024);
builder.Services.AddSingleton<ServiceDiscoveryServer>();
builder.Services.AddSingleton(options);
builder.Services.AddSingleton<IServerManagerLogic, ServerManagerLogic>();
builder.Services.AddSingleton<ILoadBalancer, LoadBalancer>();
builder.Services.AddSingleton<ServiceDiscoveryService>();
builder.Services.AddSingleton<IMulticastClient, MulticastClient>();
builder.Services.AddSingleton(store);
builder.Services.AddSingleton(new StartupState(network, startupProblem));
builder.Services.AddSingleton<ServerSettings>();
builder.Services.AddSingleton<SettingsAccess>();

if (httpsPort > 0)
{
    builder.Services.AddHttpsRedirection(o => o.HttpsPort = httpsPort);
}

builder.WebHost.ConfigureKestrel(opt =>
{
    // One certificate (file or certificate store) for the web and gRPC. Only loaded if something needs it,
    // and it fails instead of falling back to plain text. Without any, the server creates its own.
    var certificate = network.NeedsCertificate
        ? ServerCertificate.Load(network, settingsFolder)
        : null;

    opt.ListenAnyIP(httpPort);

    if (httpsPort > 0)
    {
        opt.ListenAnyIP(httpsPort, listenOptions => listenOptions.UseHttps(certificate!));
    }

    // gRPC needs HTTP/2, so it has its own port. Without TLS there is no protocol negotiation and the port
    // must be HTTP/2 only. With TLS, HTTP/1.1 is also accepted so that connections which only read the
    // certificate (.NET Framework clients) are not logged as errors.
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

if (startupProblem != null)
{
    app.Logger.LogError(
        "The network settings saved from the web have been ignored: {Problem} File: {File}", startupProblem, store.FilePath);
}

// Read from ASP.NET Core itself: its version can differ from the version of the .NET runtime.
var runtimeProblem = RuntimeSecurity.FindProblem(
    typeof(WebApplication).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion);

if (runtimeProblem != null)
{
    app.Logger.LogWarning("{Problem}", runtimeProblem);
}

// Announce the server for auto discovery. Kestrel hosts the service, so Start() is not called.
app.Services.GetRequiredService<ServiceDiscoveryServer>().StartAutoDiscovery();

if (!string.IsNullOrEmpty(options.ApiKey) && !options.UseSecureConnection)
{
    app.Logger.LogWarning("ApiKey is configured without UseSecureConnection: the key travels in clear text.");
}

if (string.IsNullOrEmpty(options.ApiKey))
{
    app.Logger.LogWarning("There is no ApiKey: any machine that reaches port {Port} can register and find services.", options.Port);
}

if (network.NeedsCertificate && ServerCertificate.IsMissing(network))
{
    app.Logger.LogWarning(
        "There is no certificate, so the server uses one created by itself: browsers show a warning and clients reject it. " +
        "Add yours in the web: Settings, Certificate.");
}

if (!options.UseSecureConnection)
{
    app.Logger.LogWarning("gRPC is not encrypted: clients need UseSecureConnection = false. Change it in the web: Settings, gRPC server.");
}

if (!authentication.Enabled && !authentication.SetupPending)
{
    app.Logger.LogWarning("There is no web login: anyone who reaches the web can see the services. Changes are only allowed from this machine.");
}

if (authentication.Enabled && httpsPort <= 0)
{
    app.Logger.LogWarning("Web authentication without https: the password travels in clear text.");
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

// gRPC clients do not follow redirects, and many health probes do not either.
if (httpsPort > 0)
{
    app.UseWhen(context => context.Connection.LocalPort != options.Port &&
                           !context.Request.Path.StartsWithSegments(WebMetrics.HealthPath), web => web.UseHttpsRedirection());
}

app.UseWebSecurity();
app.UseAuthentication();
app.UseAuthorization();
app.UseFirstSetup(authentication);
app.UseAntiforgery();
app.MapWebMetrics(authentication, effective["Metrics:Token"]);
app.MapStaticAssets();
app.MapGrpcService<ServiceDiscoveryServer>();

app.MapRazorComponents<App>()
    .AddInteractiveServerRenderMode()
    .RequireAuthorization(WebAuthenticationExtensions.Policy);
app.MapWebAuthentication(authentication);

// Kestrel logs addresses such as http://[::]:5294, which browsers cannot open.
app.Lifetime.ApplicationStarted.Register(() =>
{
    app.Logger.LogInformation(
        "Open the web at {Url} (port {GrpcPort} is only for gRPC clients)",
        httpsPort > 0 ? $"https://localhost:{httpsPort}" : $"http://localhost:{httpPort}",
        options.Port);

    if (authentication.SetupPending)
    {
        app.Logger.LogWarning(
            "First start: open the web and create the user. From another machine, or with Docker, it asks for the code {Code}",
            app.Services.GetRequiredService<SettingsAccess>().SetupCode);
    }
    else if (!authentication.Enabled)
    {
        app.Logger.LogInformation(
            "No web login. To change settings from another machine use the code {Code}",
            app.Services.GetRequiredService<SettingsAccess>().SetupCode);
    }
});

app.Run();
