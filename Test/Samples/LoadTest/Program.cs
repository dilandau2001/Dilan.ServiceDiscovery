// Measures a running discovery server: keeps many instances registered while many callers ask for them.
// Never point it to a production server. Example:
//   dotnet run -c Release --project Test/Samples/LoadTest -- --instances 1000 --callers 64 --seconds 60 --no-tls

using System.Collections.Concurrent;
using System.Diagnostics;
using Dilan.GrpcServiceDiscovery.Grpc;
using Grpc.Core;
using Grpc.Net.Client;

var host = Text("--host", "localhost");
var port = Number("--port", 6000);
var instances = Number("--instances", 1000);
var services = Number("--services", 20);
var callers = Number("--callers", 64);
var connections = Number("--connections", 8);
var seconds = Number("--seconds", 60);
var secure = !args.Contains("--no-tls");
var apiKey = Text("--api-key", Environment.GetEnvironmentVariable("SERVICE_DISCOVERY_API_KEY") ?? "");

var headers = new Metadata();

if (apiKey.Length > 0)
    headers.Add(StaticHelpers.ApiKeyHeader, apiKey);

var channels = Enumerable.Range(0, connections).Select(_ => CreateChannel()).ToArray();
var clients = channels.Select(n => new DiscoveryService.DiscoveryServiceClient(n)).ToArray();
using var stop = new CancellationTokenSource();
var registrations = new Recorder();
var lookups = new Recorder();

Console.WriteLine($"Registering {instances} instances of {services} services in {host}:{port}...");
var ready = new CountdownEvent(instances);
var registering = Enumerable.Range(0, instances).Select(Register).ToArray();

if (!ready.Wait(TimeSpan.FromSeconds(60)))
{
    Console.WriteLine($"Only {instances - ready.CurrentCount} registered. Last error: {registrations.LastError}");
    return 1;
}

Console.WriteLine($"All registered. {callers} callers during {seconds} s...");
var watch = Stopwatch.StartNew();
var missing = 0;
var calling = Enumerable.Range(0, callers).Select(Call).ToArray();

// An instance that disappears while it keeps registering means that the server does not keep up.
while (watch.Elapsed.TotalSeconds < seconds)
{
    await Task.Delay(TimeSpan.FromSeconds(Math.Min(10, Math.Max(0.1, seconds - watch.Elapsed.TotalSeconds))));
    var available = await CountAvailable();
    missing = Math.Max(missing, instances - available);
    Console.WriteLine($"{watch.Elapsed.TotalSeconds,6:N0} s  lookups {lookups.Count,12:N0}  errors {lookups.Errors + registrations.Errors,4}  available {available}/{instances}");
}

var elapsed = watch.Elapsed.TotalSeconds;
stop.Cancel();
await Task.WhenAll(calling.Concat(registering));

Console.WriteLine();
lookups.Print("GetService", elapsed);
registrations.Print("RegisterService", null);
Console.WriteLine($"Instances lost: {missing}");

foreach (var channel in channels)
    channel.Dispose();

return lookups.Errors + registrations.Errors + missing == 0 ? 0 : 1;

async Task Register(int number)
{
    await Task.Yield();
    var client = clients[number % clients.Length];
    var dto = new ServiceDto
    {
        ServiceName = "Load" + number % services,
        ServiceHost = "10.0.0.1",
        ServicePort = 1 + number,
        HealthState = EnumServiceHealth.Healthy,
        Metadata = { ["Weight"] = "1", ["Cpu"] = "10", ["MachineName"] = "load-test" }
    };
    var first = true;

    while (!stop.IsCancellationRequested)
    {
        var wait = 1.0;
        var start = Stopwatch.GetTimestamp();

        try
        {
            var response = await client.RegisterServiceAsync(dto, headers, DateTime.UtcNow.AddSeconds(5));

            if (response.Ok)
            {
                registrations.Add(start);
                wait = Math.Max(1, response.RefreshRateSeconds);

                if (first)
                    ready.Signal();

                first = false;
            }
            else
            {
                registrations.Fail(response.Error);
            }
        }
        catch (RpcException e)
        {
            registrations.Fail(e.Status.ToString());
        }

        try
        {
            await Task.Delay(TimeSpan.FromSeconds(wait), stop.Token);
        }
        catch (OperationCanceledException)
        {
        }
    }

    // Leaves the server as it was found, except for the offline instances.
    dto.HealthState = EnumServiceHealth.Offline;

    try
    {
        await client.RegisterServiceAsync(dto, headers, DateTime.UtcNow.AddSeconds(5));
    }
    catch (RpcException)
    {
    }
}

async Task Call(int number)
{
    await Task.Yield();
    var client = clients[number % clients.Length];
    var turn = number;

    while (!stop.IsCancellationRequested)
    {
        var start = Stopwatch.GetTimestamp();

        try
        {
            var response = await client.GetServiceAsync(
                new GetServiceRequest { Name = "Load" + turn++ % services, Key = turn.ToString() }, headers, DateTime.UtcNow.AddSeconds(5));

            if (response.Ok)
                lookups.Add(start);
            else
                lookups.Fail(response.Error);
        }
        catch (RpcException e)
        {
            lookups.Fail(e.Status.ToString());
        }
    }
}

async Task<int> CountAvailable()
{
    var total = 0;

    for (var i = 0; i < services; i++)
        total += (await clients[0].FindServiceAsync(new FindServiceRequest { Name = "Load" + i }, headers, DateTime.UtcNow.AddSeconds(30))).Services.Count;

    return total;
}

GrpcChannel CreateChannel()
{
    var handler = new SocketsHttpHandler();

    if (args.Contains("--allow-invalid-certificate"))
        handler.SslOptions.RemoteCertificateValidationCallback = (_, _, _, _) => true;

    return GrpcChannel.ForAddress($"{(secure ? "https" : "http")}://{host}:{port}", new GrpcChannelOptions
    {
        HttpHandler = handler,
        DisposeHttpClient = true,
        MaxReceiveMessageSize = null
    });
}

string Text(string name, string missingValue)
{
    var index = Array.IndexOf(args, name);
    return index >= 0 && index + 1 < args.Length ? args[index + 1] : missingValue;
}

int Number(string name, int missingValue) => int.Parse(Text(name, missingValue.ToString()));

/// <summary>
/// Counts calls and keeps their duration in buckets of 10 microseconds, so long tests do not use more memory.
/// </summary>
internal sealed class Recorder
{
    private const int BucketMicroseconds = 10;
    private readonly long[] _buckets = new long[500_001];
    private long _count;
    private long _errors;
    private readonly ConcurrentDictionary<string, int> _messages = new();

    public long Count => Interlocked.Read(ref _count);

    public long Errors => Interlocked.Read(ref _errors);

    public string LastError => _messages.Keys.LastOrDefault() ?? "none";

    public void Add(long start)
    {
        var bucket = (long)(Stopwatch.GetElapsedTime(start).TotalMicroseconds / BucketMicroseconds);
        Interlocked.Increment(ref _buckets[Math.Min(bucket, _buckets.Length - 1)]);
        Interlocked.Increment(ref _count);
    }

    public void Fail(string message)
    {
        Interlocked.Increment(ref _errors);
        _messages.AddOrUpdate(message, 1, (_, n) => n + 1);
    }

    public void Print(string name, double? elapsed)
    {
        Console.WriteLine($"{name}: {Count:N0} calls{(elapsed is { } s ? $", {Count / s:N0} per second" : "")}, {Errors} errors");
        Console.WriteLine($"  ms: p50 {Percentile(0.5):N2}  p95 {Percentile(0.95):N2}  p99 {Percentile(0.99):N2}  p99.9 {Percentile(0.999):N2}  max {Percentile(1):N2}");

        foreach (var message in _messages)
            Console.WriteLine($"  {message.Value} x {message.Key}");
    }

    private double Percentile(double fraction)
    {
        var target = (long)Math.Ceiling(Count * fraction);
        long seen = 0;

        for (var i = 0; i < _buckets.Length; i++)
        {
            seen += _buckets[i];

            if (seen >= target)
                return (i + 1) * BucketMicroseconds / 1000.0;
        }

        return 0;
    }
}
