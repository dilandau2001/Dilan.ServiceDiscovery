# Dilan.ServiceDiscovery

[![standard-readme compliant](https://img.shields.io/badge/readme%20style-standard-brightgreen.svg?style=flat-square)](https://github.com/RichardLitt/standard-readme)

[![NuGet version (Dilan.GrpcServiceDiscovery.Grpc)](https://img.shields.io/nuget/v/Dilan.GrpcServiceDiscovery.Grpc?style=flat-square)](https://www.nuget.org/packages/Dilan.GrpcServiceDiscovery.Grpc/)

![Code Coverage](https://img.shields.io/badge/Code%20Coverage-89%25-success?style=flat)

This library provides a fast, easy to setup way to implement a discovery service pattern within any .NET solution/project.
Although there are several other more complex solutions out there that you might have considered, this one of mine have some features you might find matching your problem
as it matched mine.
- This library is fully developed in C# for both server and client sides.
- The library itself is netstandard 2.0, which means it is compatible with both full framework and Core frameworks up to now.
- This library comes with both server and client side implemented in a single dll.
- This library does not make use of Core Web app libraries to accompish its purpose. Most of discovery services out there are based on Web apps, which in the C# core world it means to have a strong dependency on Core Web app libraries and their dependency hell. You won't be able to have Full framework services and use Web Apps with updated libraries.
- This library is coded having dependency injection in mind. Most behaviours can be configured and changed by modifying registered items in whatever injection framework you decide to use.
- This library comes with an auto-discover logic that reduces the number of parameters to be configured.
- This library supports SSL security and an optional api key.
- The server can choose the instance to call (load balancing), with nine strategies.
- Clients keep working while the server does not answer, and avoid the instances they cannot reach.
- Metrics for Prometheus and a health check.
- Prepared for Dockerization


Dependencies:
- For every logic I strong believe in the use of state machines. I really like the use of Appcelerator as my state machine framework and that is one of the few dependencies this library has from nuget.
- The other one is GRPC. GRPC is very popular nowadays as a fast and reliable communication system which is Open Source, supported by Google and multi-platform.

The BlazorServer that is also available in this library is just a front end of the server logic and thus, its use is optional. If you prefer running the discovery server in other application you can do so very easily.


## Table of Contents

- [Background](#Background)
- [Install](#install)
- [Usage](#usage)
- [API](#api)
- [Contributing](#contributing)
- [Pending](#Pending)
- [License](#license)

See also the [Wiki](https://github.com/dilandau2001/Dilan.ServiceDiscovery/wiki), with the code for each use case and a picture of each option, and
the [changelog](CHANGELOG.md).

## Background

The need for this library came from a project I was working on where we had several web apps that were develop using Core 2.0. Those apps were dependant on Microsoft
core web app packages. In this project we also had some services running as windows service, using framework 4.8 and we were lucky or unlucky to share several common libraries as those services were also making use of Microsoft web packages for health checks.
Due to cybersecurity reasons we were forced to upgrade our web apps to updated versions of Core.Web libraries, which seemed to be impossible without destroying many things, because new libraries were not compatible with 4.8 framework.

By using this discovery service pattern that is based in GRCP we were able to reduce services configuration and the dependency on Core.Web libraries. (which by the way is a real pain)

I know is not the current trend, where everything has to be a wep application to be "modern", but this is a clean solution to have a discovery server pattern that would be used with several different services wihout adding a ton of core.web dependencies
and allowing having functionality between full framework and updated web apps, while still being multi platform.

With this library you will be able to still have old style window full framework services, that can register into the service discovery and be communicated with.
With the same library you can have state of the art web apps that can register into the service discovery and be communicated with.

This discovery server now becames a healthCheck provider, a DNS server and a load balancer, all together in a small, efficient and fast web application.

This library comes in two assemblies:
- Gprc dll assembly is where you will find both client, and server implementations.
- Blazor server app, you can consider it like a sample application that make use of the Gprc server side and work as a front end for it.

## Install

Easiest way is download the code and compile it. You can also get it from nuget or from github releases.

### The Library

nuget package available
https://www.nuget.org/packages/Dilan.GrpcServiceDiscovery.Grpc

```powershell
dotnet add package Dilan.GrpcServiceDiscovery.Grpc
```

### The Blazor Server app

See release assets:
https://github.com/dilandau2001/Dilan.ServiceDiscovery/releases

It needs the ASP.NET Core 10 runtime. The first time, the web asks you to create the user, and the rest is configured there. To run it in Docker, see [HowToDocker.md](HowToDocker.md).

## Usage

### Server side.

The server constructor looks like this

```

        public ServiceDiscoveryServer(
            ILogger<ServiceDiscoveryServer> logger,
            IServerManagerLogic logic,
            ServiceConfigurationOptions options,
            IMulticastClient client)

```

Where
- logger: Is the logging instance you are using for tracing. This library provides a ConsoleLogger. You can use your own or default microsoft ones.
- logic: Where the list of registered service and the logic lies. You would use a ServerManagerLogic instance.
- options: Where the server option lie.
- client: multicast client that is used for the autodiscovery feature if configured.

There is another constructor with an `ILoadBalancer`, to choose the instances with your own criterion.

If you are not using dependency injection, and you like default options, you would create an instance and start your discovery server like this:

```
        var options = new ServiceConfigurationOptions();

        var server = new ServiceDiscoveryServer(
            new ConsoleLogger<ServiceDiscoveryServer>(),
            new ServerManagerLogic(options),
            options,
            new MulticastClient(new ConsoleLogger<MulticastClient>()));

        server.Start();

```

Options of `ServiceConfigurationOptions`:

| Option | Default | Meaning |
|---|---|---|
| `Port` | `6000` | gRPC port. |
| `RefreshTimeInSeconds` | `1` | How often clients register again. |
| `TimeOutInSeconds` | `5` | Without news for this long, an instance is offline. Use at least three times the refresh time. |
| `TimeOutCheckingTimeMs` | `1000` | How often the time out is checked. |
| `RemoveOfflineAfterSeconds` | `3600` | Offline instances are removed after this time. `0` keeps them. |
| `MaxInstances` | `10000` | More registrations are rejected. |
| `EnableAutoDiscover` | `true` | Announces the server in the local network by multicast. |
| `AutoDiscoverMulticastGroup` | `224.0.0.100` | Multicast group of the announcements. |
| `AutoDiscoverPort` | `5478` | Multicast port (UDP). |
| `AutoDiscoverFreq` | `5` | Seconds between announcements. |
| `UseSecureConnection` | `false` | gRPC over TLS. See [Certificates](#certificates-secure-connection). |
| `UseCertificateFile` | `false` | `true` reads a pfx file, `false` searches the certificate stores. |
| `CertificateIssuerName` | `dilan.ServiceDiscovery` | Certificate to search in the stores. |
| `CertificateFilePath` | empty | Path of the pfx. |
| `UseCertificateFilePassword` | empty | Password of the pfx. |
| `ApiKey` | empty | Key required to the clients. Empty disables it. |
| `PreviousApiKey` | empty | Also accepted, to change the key without stopping anything. |
| `ServiceApiKeys` | empty | Keys of specific services, by name. |
| `LoadBalancingStrategy` | `RoundRobin` | How `GetService` chooses. See [Load balancing](#load-balancing). |
| `LoadBalancingOverrides` | empty | Strategy of specific services, by name. |

If you use the BlazorServer server, this is done for you.

### Server side: Blazor Server App

The BlazorServer is a Blazor application that provide a nice front end of the server discovery. 
As it is based in a Blazor application it can be run in several ways:
- You can deploy it in a Docker container.
- You can run it as dot net application by using dot net run.
- You can run it as console. Only with a certificate of the machine store you may need to do it as administrator, to read its private key.
- You can run it within visual studio.
- You can run the published executable

It is not prepared for IIS: the gRPC service needs a port of its own, which IIS would not open.

Service configuration is read from app settings and can be manually modified to match your needs.

The file `appsettings.json` looks like this. You do not need to change it: most values can be changed in the [Settings page](#settings-page).

```json
{
  "Logging": {
    "LogLevel": {
      "Default": "Information",
      "Microsoft.AspNetCore": "Warning"
    }
  },
  "AllowedHosts": "*",
  "HttpPort": 5294,
  "HttpsPort": 5295,
  "ServiceConfigurationOptions": {
    "Port": 6000,
    "RefreshTimeInSeconds": 3,
    "TimeOutInSeconds": 10,
    "TimeOutCheckingTimeMs": 1000,
    "RemoveOfflineAfterSeconds": 3600,
    "MaxInstances": 10000,
    "EnableAutoDiscover": true,
    "AutoDiscoverMulticastGroup": "224.0.0.100",
    "AutoDiscoverPort": 5478,
    "AutoDiscoverFreq": 5,
    "CertificateIssuerName": "dilan.ServiceDiscovery",
    "UseCertificateFile": false,
    "CertificateFilePath": "dilan.serviceDiscovery.pfx",
    "UseCertificateFilePassword": "",
    "ApiKey": ""
  },
  "WebAuthentication": {
    "UserName": "",
    "Password": ""
  },
  "Metrics": {
    "Token": ""
  }
}
```

### Certificates (secure connection)

The gRPC server and the Blazor web use the same certificate, configured in `ServiceConfigurationOptions`:

| Option | Meaning |
|---|---|
| `UseSecureConnection` | gRPC over TLS. If you do not write it, the web server decides it in its first start: on if it finds your certificate, off otherwise. Later it only changes if you change it. |
| `UseCertificateFile` | `true`: load a pfx file. `false`: search the Personal store (CurrentUser and LocalMachine). |
| `CertificateFilePath` | Path of the pfx. If empty, `CertificateIssuerName` + `.pfx`. |
| `UseCertificateFilePassword` | Password of the pfx. |
| `CertificateIssuerName` | Subject name, thumbprint or issuer name used to search the store. |

Only RSA certificates are supported, and the gRPC server needs the private key to be exportable.
The web always uses https unless `HttpsPort` is `0`.

If there is no certificate in the store, the web server creates its own (`web-settings/generated.pfx`), so it always starts. Browsers
show a warning and clients reject it: add yours in the [Settings page](#settings-page), where you can also upload the pfx. A
certificate that is configured but cannot be used (missing file, wrong password, expired) is an error, and the server does not start.

Create a self-signed certificate (no administrator needed):

```powershell
.\scripts\New-ServiceDiscoveryCertificate.ps1 -Password (Read-Host -AsSecureString) -Trust
```

Clients must connect using a name or ip included in the certificate (add others with `-ExtraDnsNames` / `-ExtraIpAddresses`).
Clients validate the certificate by default. `AllowInvalidCertificates = true` accepts any certificate (testing only).

Never commit the password. In development use user secrets, elsewhere an environment variable:

```powershell
dotnet user-secrets --project Src/BlazorServer set "ServiceConfigurationOptions:UseCertificateFilePassword" "yourpassword"
```

### Hosting

There are two ways of hosting the server:

- `ServiceDiscoveryServer.Start()`: self hosted with `Grpc.Core`. It works on .NET Framework, but `Grpc.Core` is deprecated.
- ASP.NET Core with `Grpc.AspNetCore` (what the Blazor app does): register `ServiceDiscoveryServer` as a singleton,
  `app.MapGrpcService<ServiceDiscoveryServer>()` on an HTTP/2 endpoint and call `StartAutoDiscovery()` instead of `Start()`.

Clients are the same in both cases.

### .NET Framework

The library is netstandard 2.0. On .NET Framework the client uses the native Grpc.Core channel, and a server using TLS needs a certificate created with the `Microsoft Enhanced RSA and AES Cryptographic Provider` (the script does so).

### Authentication (optional)

- **gRPC**: set `ServiceConfigurationOptions:ApiKey` in the server and `ApiKey` in `ClientConfigurationOptions`. Use it with `UseSecureConnection`.
- **Web**: the first time, it asks you to create the user or to continue without login. From another machine it also asks for the code
  written in the server log. You can also set `WebAuthentication:UserName` and `WebAuthentication:Password`, and then it does not ask.

The server warns when it starts if one of them is disabled. Without a web login everybody can see the
services, but only the server machine (or who has the code written in the log) can change them. To install it automatically without login,
set `WebAuthentication:SetupDone` to `true`.

More options of `ServiceConfigurationOptions`, only in the configuration files or environment variables:

- `ServiceApiKeys`: a key of its own for some services, for example `ServiceApiKeys:Orders`. Only a client with that key can
  register `Orders`, so nobody who knows the shared `ApiKey` can impersonate it.
- `PreviousApiKey`: also accepted as `ApiKey`. To change the key without stopping anything: put the old one here and the new
  one in `ApiKey`, update the clients, and remove it.
- `MaxInstances` (10000): more registrations are rejected.

### Production checklist

1. `UseSecureConnection` with a certificate the clients trust, and `AllowInvalidCertificates = false` in them.
2. `ApiKey`, the web login and, if you use Prometheus, `Metrics:Token`.
3. The ports reachable only from the networks that need them.
4. `/healthz` and the alerts of [Metrics and health](#metrics-and-health).
5. The latest .NET patch. The server warns when it starts if important security fixes are missing.
6. Clients call `Stop` when they close, so the server stops handing them out at once.

There is a single server. While it is down the clients use the instances they already know (see below), but new instances are
not found until it is back.

### Settings page

The web has a **Settings** page, with a picture of each option, in three parts:

- **gRPC server**: what the services use. Api key, registration times, auto discovery, load balancing, gRPC port and TLS.
- **This web**: the login and the ports for browsers.
- **Certificate**: the one that both use. Upload your pfx, or choose one of the server.

They are saved in `web-settings/` next to the application, or in the folder of `SettingsFolder` (secrets encrypted, the password hashed).
It must be kept between deployments, and only the user of the server should be able to read it: it also has the uploaded certificate.

- Priority: environment variables and command line, then the Settings page, then the configuration files.
- Ports, TLS and certificate apply after a restart. If the server cannot start with them, they are ignored.
- Without a web login, settings can only be changed from the server machine, or with the code written in the log.
- Behind a reverse proxy on the same machine every request looks local: enable the web login.
- To start over, delete `web-settings/web-settings.json`.

### Load balancing

Besides the list of instances (`FindService`), a client can ask the server to choose one (`GetService`):

```csharp
var response = await client.GetService("Orders");

if (response.Ok)
{
    // call response.Service.ServiceHost : response.Service.ServicePort
}
```

The calls go directly from the caller to the chosen instance: the server only chooses, in a few microseconds,
among the enabled and healthy instances. The strategy is configured in the server
(`ServiceConfigurationOptions.LoadBalancingStrategy`, per service in `LoadBalancingOverrides`, or from the Settings page):

| Strategy | Chooses | Needs |
|---|---|---|
| `RoundRobin` (default) | Each instance in turn | Nothing |
| `WeightedRoundRobin` | In turn, proportionally to the weight, spread evenly (smooth, as NGINX) | `Weight` in the client options |
| `Random` | At random, proportionally to the weight | Optional `Weight` |
| `LeastConnections` | The fewest requests in progress for its weight | `TrackRequest` in the services |
| `PowerOfTwoChoices` | The less loaded of two random instances | `TrackRequest` in the services |
| `LeastResponseTime` | The fastest, taking into account its requests in progress | `TrackRequest` in the services |
| `ResourceBased` | At random, more likely with more free CPU | `SystemInfoMetadataProvider` |
| `ConsistentHash` | Always the same instance for the same key (sticky sessions, caches) | A key in `GetService`, or the caller IP is used |
| `Principal` | The principal instance, the others only if there is none (active - passive) | Nothing |

Services report their load by wrapping each request they attend:

```csharp
using (client.TrackRequest())
{
    // attend the request
}
```

The load travels with each registration, so it is a few seconds old: the server also counts the instances it has
handed out since then. Your own criterion can be plugged in with `ILoadBalancer`.

### The manual in the web

The **Manual** page of the web has two parts. **How to start** shows the code of the client for each use case, with the settings
it expects in the web, and **Options** explains each one with a picture. It can be read without logging in, even when the web login is enabled, because it shows nothing about the server: neither its data nor its settings.

### When something fails

- **The server does not answer**: `FindService` and `GetService` use the instances found before, with the same strategy, and set
  `FromCache` in the response. They are kept for `CacheMaxAgeSeconds` (1 hour, 0 disables it). The client keeps
  trying to register and goes back to normal by itself.
- **The server restarts**: its list starts empty and the clients fill it again in a few seconds. Meanwhile, they use what they know.
- **The server hangs**: each call ends after `RequestTimeoutSeconds` (5).
- **A service stops**: with `Stop` or `Dispose` it disappears at once. If it crashes, after `TimeOutInSeconds`.
- **Offline instances** are removed after `RemoveOfflineAfterSeconds` (1 hour, 0 keeps them). Disabled ones are always kept.

### When a client cannot connect to an instance

An instance can be healthy for the server and still be out of reach for a client, because of a firewall or a route.
Only the client can know it. `CallService` takes care: it asks for an instance, makes your call and, if it is not
possible to connect, tries another one (`MaxAttempts`, 3):

```csharp
var orders = await client.CallService("Orders", service =>
    http.GetStringAsync($"https://{service.ServiceHost}:{service.ServicePort}/orders"));
```

If none works it throws `ServiceUnreachableException`, with the addresses it tried. Only connection errors are tried again.
With a time out or a lost connection the service may have attended the request, so the error is thrown as it is.

To make the calls yourself, tell the client how they went:

```csharp
var found = await client.GetService("Orders");
// ... it is not possible to connect:
client.ReportFailure(found.Service, "Connection refused");
```

- That client stops receiving the instance for `UnreachableSeconds` (10). The time doubles if it fails again, up to 5 minutes.
  `ReportSuccess` forgets the problem; `CallService` does it for you.
- The other clients are not affected: one badly configured machine must not take a good service down.
- If there is no alternative, `GetService` returns the instance anyway with `AllUnreachable` set. The same happens with the
  `Principal` strategy when the principal fails, because using a passive instance could leave two of them active.
- The Services page and the metric `service_discovery_server_connection_problems` show who cannot connect to whom, if the
  client is registered.

Some firewalls discard the packets without answering, and each call waits until its time out. With `TestConnection = true`,
`GetService` opens a TCP connection first (`TestConnectionTimeoutMs`, 1000) and only returns instances that accept it.
Each one is tested every 30 seconds at most.

### Metrics and health

The web server publishes, on the web ports:

- `/healthz`: answers `200` while the server is running. Always open, also by http without redirection.
- `/metrics`: metrics in Prometheus format. They include names and addresses of services, so:
  - with `Metrics:Token` set (`Metrics__Token`, or `METRICS_TOKEN` in the Docker `.env` file), they need the header `Authorization: Bearer <token>`.
  - without a token they are open, unless the web login is enabled: then only a signed in browser can read them.

| Metric in Prometheus | Labels | Meaning |
|---|---|---|
| `service_discovery_server_instances` | `service`, `state` | Instances now: `available`, `disabled`, `starting`, `unhealthy`, `offline` |
| `service_discovery_server_expirations_total` | `service` | Instances that stopped registering (stopped, crashed or lost the network) |
| `service_discovery_server_registrations_total` | `service`, `result` | Registrations received |
| `service_discovery_server_rejected_calls_total` | `method` | Calls with a wrong or missing api key |
| `service_discovery_server_lookups_total` | `method`, `service`, `result` | `FindService` and `GetService` calls: `ok`, `no_instance`, `error` |
| `service_discovery_server_lookup_duration_seconds` | `method` | Time the server needs to answer them (histogram) |
| `service_discovery_server_assignments_total` | `service`, `address`, `strategy` | Times the load balancer chose each instance |
| `service_discovery_server_connection_problems` | `caller`, `service`, `address` | Registered callers that cannot connect to an instance |

Names that nobody has registered are counted as `(unknown)`. The metrics of Kestrel, ASP.NET Core and the .NET runtime
are also included.

```yaml
# prometheus.yml
scrape_configs:
  - job_name: service-discovery
    scheme: https
    authorization:
      credentials: <token>
    tls_config:
      ca_file: server.crt     # only for self-signed certificates
    static_configs:
      - targets: ["discovery-server:5295"]
```

Useful alerts (a service stopped on purpose also has no available instance, until it is removed from the list):

| Alert | Expression |
|---|---|
| The server does not answer | `up{job="service-discovery"} == 0` |
| A service has no available instance | `service_discovery_server_instances{state="available"} == 0` |
| Instances are going down | `increase(service_discovery_server_expirations_total[5m]) > 0` |
| Callers do not find a service | `sum by (service) (rate(service_discovery_server_lookups_total{result="no_instance"}[5m])) > 0` |
| A service cannot connect to another | `service_discovery_server_connection_problems > 0` |
| Wrong api keys | `increase(service_discovery_server_rejected_calls_total[5m]) > 0` |

The library publishes them with `System.Diagnostics.Metrics`, also on .NET Framework, and has no dependency on Prometheus or
OpenTelemetry. To collect them in your own application, server or client, listen to the meter `DiscoveryMetrics.MeterName`:

```csharp
services.AddOpenTelemetry().WithMetrics(m => m.AddMeter(DiscoveryMetrics.MeterName).AddPrometheusExporter());
```

Clients publish `service_discovery.client.connected` (1 or 0), `service_discovery.client.connections`,
`service_discovery.client.registrations`, `service_discovery.client.lookup.duration` and `service_discovery.client.unreachable`.

### Docker

New to Docker? Follow the step by step guide in [HowToDocker.md](HowToDocker.md).

There is nothing to configure before. Run this, open the web and create the user with the code of `docker logs discovery`:

```powershell
docker run -d --name discovery --restart unless-stopped -p 5294:5294 -p 5295:5295 -p 6000:6000 -v discovery:/data ghcr.io/dilandau2001/dilan-servicediscovery
```

It uses the published image, [`ghcr.io/dilandau2001/dilan-servicediscovery`](https://github.com/dilandau2001/Dilan.ServiceDiscovery/pkgs/container/dilan-servicediscovery).
It is built again every month with the security fixes of Linux and .NET. To build your own, use `docker compose up --build -d`.

With `docker compose up -d` you get the same. Optionally, a `.env` file can fix the api key, the login and the token of the metrics.

Web: https://localhost:5295, gRPC: port 6000. The settings are kept in the volume. Auto discovery (multicast) does not leave the Docker network, so clients must set `DiscoveryServerHost`.
Any option can be overridden with environment variables such as `ServiceConfigurationOptions__Port`.

### Performance

`GetService` takes less than 0.1 ms in the server. Measure your own machine with the load test, never against a server in use:

```powershell
dotnet run -c Release --project Test/Samples/LoadTest -- --instances 1000 --callers 64 --seconds 60 --no-tls
```

### Client side

The quickest way to start is the page **Manual > How to start** of the web. Its samples are in
[Src/BlazorServer/Samples](Src/BlazorServer/Samples). TLS is off by default in the library, in client and server, and on in
the web server: set `UseSecureConnection` to the same value in both sides.

The client constructor looks like this

```

        public ServiceDiscoveryClient(
            ILogger<ServiceDiscoveryClient> logger,
            ClientConfigurationOptions options,
            IMulticastClient multicastClient,
            IEnumerable<IMetadataProvider> metadataProviders)

```

Where
- logger: Is the logging instance you are using for tracing. This library provides a ConsoleLogger.
- metadataProviders: List of metadata providers. Metadata providers are used every time the client registers information into the discovery server.
- options: Where the client options lie.
- multicastClient: multicast client that is used for the autodiscovery feature if configured.

If you are not using dependency injection, and you like default options, you would instance and start your discovery client like this:

```
        var options = new ClientConfigurationOptions();

        var client = new ServiceDiscoveryClient(
            new ConsoleLogger<ServiceDiscoveryClient>(),
            options,
            new MulticastClient(new ConsoleLogger<MulticastClient>()),
            new List<IMetadataProvider>{new SystemInfoMetadataProvider()});

        await client.Start();

```


Options of `ClientConfigurationOptions`:

| Option | Default | Meaning |
|---|---|---|
| `DiscoveryServerHost` | empty | Name or ip of the server. Empty uses auto discovery. |
| `Port` | `6000` | gRPC port of the server. |
| `ServiceName` | `ServiceName` | Name to register. |
| `ServiceAddress` | ip of this machine | Address given to the callers. Set it in containers or with several network cards. |
| `CallbackPort` | `6001` | Port where this service listens. |
| `Scope` | empty | Group or environment of this service. |
| `AutoDiscoverMulticastGroup` | `224.0.0.100` | The same as in the server. |
| `AutoDiscoverPort` | `5478` | The same as in the server. |
| `UseSecureConnection` | `false` | TLS. The same as in the server. |
| `AllowInvalidCertificates` | `false` | Accepts any certificate. Only for tests: somebody could impersonate the server. |
| `ApiKey` | empty | Key of the server, if it requires one. |
| `Weight` | `1` | Capacity of this instance, from 1 to 10000. See [Load balancing](#load-balancing). |
| `RequestTimeoutSeconds` | `5` | Maximum time of each call to the server. |
| `CacheMaxAgeSeconds` | `3600` | Age of the known instances used while the server does not answer. `0` disables it. |
| `UnreachableSeconds` | `10` | Time without using an instance after a connection failure. It doubles if it fails again. |
| `MaxAttempts` | `3` | Instances that `CallService` tries. |
| `TestConnection` | `false` | Checks the connection before `GetService` returns an instance. |
| `TestConnectionTimeoutMs` | `1000` | Maximum time of that check. |

With TLS, connect with a name or ip included in the certificate, and trust a self-signed one in the machine of the client.

## API

### Blazor Server App API

Default server will be available at:

```

https://localhost:5295/

```

The web has four pages:

- **Dashboard**: summary of the instances and their health.
- **Services**: all the registered instances in real time. You can sort, find, and enable or disable them while the server runs.
- **[Settings](#settings-page)** and **[Manual](#the-manual-in-the-web)**.

It also publishes `/healthz` and `/metrics`. See [Metrics and health](#metrics-and-health).

## Contributing

PRs accepted and I will be really greatfull for them.


## Pending

There are several things I haven't addressed yet.
- Evaluate update of Grpc.Core.
- Evaluate options to support high availability.
- Evaluate History.


## License

[MIT © Guillermo Alías](LICENSE.txt)
