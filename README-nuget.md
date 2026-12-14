# Dilan.GrpcServiceDiscovery.Grpc

A small and easy to set up service discovery for .NET, based on gRPC. Client and server come in a single
netstandard 2.0 library, so it works with both .NET Framework and modern .NET, without depending on web app libraries.

- Registration, health tracking and lookup of services.
- Auto discovery of the server by multicast.
- Principal instance (token passing) between services with the same name and scope.
- Load balancing: the server chooses one instance with round robin, weighted, least connections, least response time, CPU based, consistent hash and more.
- TLS and an optional api key.

## Quick start

This example runs without TLS to try it quickly.

```csharp
using System.Collections.Generic;
using System.Net.Http;
using Dilan.GrpcServiceDiscovery.Grpc;

// Server
var serverOptions = new ServiceConfigurationOptions { UseSecureConnection = false };
var server = new ServiceDiscoveryServer(
    new ConsoleLogger<ServiceDiscoveryServer>(),
    new ServerManagerLogic(serverOptions),
    serverOptions,
    new MulticastClient(new ConsoleLogger<MulticastClient>()));
server.Start();

// Client
var clientOptions = new ClientConfigurationOptions
{
    DiscoveryServerHost = "localhost", // leave it empty to use auto discovery
    UseSecureConnection = false,
    ServiceName = "MyService",
    CallbackPort = 6001
};
var client = new ServiceDiscoveryClient(
    new ConsoleLogger<ServiceDiscoveryClient>(),
    clientOptions,
    new MulticastClient(new ConsoleLogger<MulticastClient>()),
    new List<IMetadataProvider> { new SystemInfoMetadataProvider() });
await client.Start();

// Once connected: all the instances, or one chosen by the server
var all = await client.FindService("MyService");
var one = await client.GetService("MyService");

// Or let the client make the call, trying another instance if it cannot connect
var http = new HttpClient();
var text = await client.CallService("MyService", s => http.GetStringAsync($"https://{s.ServiceHost}:{s.ServicePort}/"));
```

TLS is off by default. The web server turns it on if it finds your certificate the first time it starts. For production set `UseSecureConnection = true` in both sides:
the server needs a certificate, and clients validate it.

While the server does not answer, the searches return the instances found before, with `FromCache` set.
Call `Stop` when the service closes, so the server stops handing it out at once.

If you make the calls yourself, use `ReportFailure` when it is not possible to connect to an instance: this client receives
another one for a while, and the server shows the problem.

## Metrics

Server and client publish metrics with `System.Diagnostics.Metrics`. Listen to the meter `DiscoveryMetrics.MeterName` with
OpenTelemetry, `dotnet-counters` or any other tool.

## Updating from 1.0.3

- Update the server first: the 1.0.3 server does not know `GetService` nor `CallService`. Clients 1.0.3 work with the new server.
- Calls to the server end after `ClientConfigurationOptions.RequestTimeoutSeconds` (5).
- While the server does not answer, searches return known instances instead of an error. Set `CacheMaxAgeSeconds = 0` for the previous behavior.
- The server removes offline instances after `RemoveOfflineAfterSeconds` (3600, 0 keeps them) and accepts up to `MaxInstances` (10000).

## Updating from 1.0.2

- `AllowInvalidCertificates` is now `false` by default.
- `UseCertificateFilePassword` has no default value anymore.
- `CertificateExporter.CreateSslServerCredentials(string)` is obsolete.

## More information

- [Documentation](https://github.com/dilandau2001/Dilan.ServiceDiscovery#readme)
- [Release notes](https://github.com/dilandau2001/Dilan.ServiceDiscovery/releases/tag/1.0.4)
- [Web dashboard server and Docker guide](https://github.com/dilandau2001/Dilan.ServiceDiscovery/blob/master/HowToDocker.md)
- [Wiki: how to start and options](https://github.com/dilandau2001/Dilan.ServiceDiscovery/wiki)
- License: MIT
