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
```

TLS is enabled by default and needs a certificate. Clients validate it.

## Updating from 1.0.2

- `AllowInvalidCertificates` is now `false` by default.
- `UseCertificateFilePassword` has no default value anymore.
- `CertificateExporter.CreateSslServerCredentials(string)` is obsolete.

## More information

- [Documentation](https://github.com/dilandau2001/Dilan.ServiceDiscovery#readme)
- [Release notes](https://github.com/dilandau2001/Dilan.ServiceDiscovery/releases/tag/1.0.3)
- [Web dashboard server and Docker guide](https://github.com/dilandau2001/Dilan.ServiceDiscovery/blob/master/HowToDocker.md)
- License: MIT
