// Sample service: registers itself in the discovery server and asks it for services.
// The defaults match the server defaults (localhost:6000 with TLS). Run with --help to see the options.

using System.Diagnostics;
using Dilan.GrpcServiceDiscovery.Grpc;
using Dilan.GrpcServiceDiscovery.SampleClient1;
using Microsoft.Extensions.Logging;

SampleSettings settings;

try
{
    settings = SampleSettings.Parse(args);
}
catch (ArgumentException e)
{
    Console.WriteLine(e.Message);
    Console.WriteLine(SampleSettings.Help);
    return 1;
}

if (settings.ShowHelp)
{
    Console.WriteLine(SampleSettings.Help);
    return 0;
}

var serviceName = settings.Name ?? Ask("Service name", "SampleService");
var callbackPort = settings.CallbackPort ?? AskPort("Port where this service listens", 5000);
var minimumLevel = settings.Verbose ? LogLevel.Trace : LogLevel.Warning;

var options = new ClientConfigurationOptions
{
    // Empty host: the server is found by auto discovery (multicast).
    DiscoveryServerHost = settings.Host,
    Port = settings.Port,
    UseSecureConnection = settings.UseTls,
    AllowInvalidCertificates = settings.AllowInvalidCertificate,
    ApiKey = settings.ApiKey,
    ServiceName = serviceName,
    CallbackPort = callbackPort,
    Scope = settings.Scope,
    Weight = settings.Weight
};

using var multicast = new MulticastClient(new LevelLogger<MulticastClient>(minimumLevel));
using var client = new ServiceDiscoveryClient(
    new LevelLogger<ServiceDiscoveryClient>(minimumLevel),
    options,
    multicast,
    new List<IMetadataProvider> { new SystemInfoMetadataProvider() });

client.ExtraData["test"] = "hello";

var server = string.IsNullOrEmpty(options.DiscoveryServerHost)
    ? "a server found by auto discovery"
    : $"{options.DiscoveryServerHost}:{options.Port}";
Console.WriteLine($"Registering '{serviceName}' in {server} ({(options.UseSecureConnection ? "TLS" : "no TLS")})...");

// Start returns without waiting for the connection: the client keeps retrying in the background.
await client.Start();

var waiting = Stopwatch.StartNew();
while (client.State != ServiceDiscoveryClient.States.Connected && waiting.Elapsed < TimeSpan.FromSeconds(10))
{
    await Task.Delay(200);
}

await ShowState();

while (true)
{
    Console.WriteLine();
    Console.Write($"1 = find '{serviceName}', 2 = show state, 3 = get one (load balanced), Enter = exit: ");
    var command = Console.ReadLine()?.Trim();

    if (command == "1")
    {
        await Find();
    }
    else if (command == "2")
    {
        await ShowState();
    }
    else if (command == "3")
    {
        await GetOne();
    }
    else if (string.IsNullOrEmpty(command))
    {
        break;
    }
}

await client.Stop();
Console.WriteLine("Stopped. The server will mark this instance offline after its time out.");
return 0;

// Prints whether the client is registered and, if not, why.
async Task ShowState()
{
    if (client.State == ServiceDiscoveryClient.States.Connected)
    {
        Console.WriteLine("Connected: the service is registered.");
        return;
    }

    if (client.State == ServiceDiscoveryClient.States.AutoDiscovering)
    {
        Console.WriteLine("Still waiting for a server announcement. Is auto discovery enabled in the server? Try --host.");
        return;
    }

    var response = await client.FindService(serviceName);
    Console.WriteLine($"Not connected yet, still retrying. {response.Error}");
    Console.WriteLine("Check the server address, --no-tls, the certificate (--allow-invalid-certificate) and --api-key.");
}

// Asks the server for the available instances of this service.
async Task Find()
{
    var watch = Stopwatch.StartNew();
    var response = await client.FindService(serviceName);
    watch.Stop();

    if (!response.Ok)
    {
        Console.WriteLine($"Request failed. {response.Error}");
        return;
    }

    if (response.Services.Count == 0)
    {
        Console.WriteLine("No healthy instance found.");
    }

    foreach (var service in response.Services)
    {
        var principal = service.Principal ? " (principal)" : string.Empty;
        Console.WriteLine($"Found = {service.ServiceName} at {service.ServiceHost}:{service.ServicePort}, scope '{service.Scope}'{principal}");
    }

    Console.WriteLine($"Request took {watch.Elapsed.TotalMilliseconds:N1} ms.");
}

// Asks the server to choose one instance with its load balancing strategy.
async Task GetOne()
{
    var watch = Stopwatch.StartNew();
    var response = await client.GetService(serviceName);
    watch.Stop();

    Console.WriteLine(response.Ok
        ? $"Chosen by {response.Strategy} = {response.Service.ServiceHost}:{response.Service.ServicePort}"
        : $"No instance. {response.Error}");
    Console.WriteLine($"Request took {watch.Elapsed.TotalMilliseconds:N1} ms.");
}

static string Ask(string question, string defaultValue)
{
    Console.Write($"{question} [{defaultValue}]: ");
    var answer = Console.ReadLine()?.Trim();
    return string.IsNullOrEmpty(answer) ? defaultValue : answer;
}

static int AskPort(string question, int defaultValue)
{
    while (true)
    {
        if (SampleSettings.TryParsePort(Ask(question, defaultValue.ToString()), out var port))
        {
            return port;
        }

        Console.WriteLine("A port is a number between 1 and 65535.");
    }
}
