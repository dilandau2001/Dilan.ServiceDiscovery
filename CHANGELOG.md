# Changelog

## 1.0.4 - 2026-12-13

- Load balancing: `GetService` asks the server for one instance, with nine strategies (round robin, weights, fewest requests in progress, fastest, free CPU, always the same one for each user, active - passive...). Choose a default one and another for specific services, from the web or the configuration files. Services report their load with `Weight` and `TrackRequest`.
- `CallService`: asks for an instance, makes your call and, if it is not possible to connect, tries another one. If you make the calls yourself, use `ReportFailure`. Optionally, `TestConnection` checks the instances before using them.
- The web shows which services cannot connect to others, and how many times each instance has been chosen.
- If the server does not answer, clients keep working with the instances they already know (`FromCache` in the response).
- Metrics of the server in Prometheus format (`/metrics`) and a health check (`/healthz`). The library publishes its metrics with `System.Diagnostics.Metrics`, also the client and on .NET Framework.
- New Manual in the web, with a picture of each option and the code of the client for 12 use cases. It can be read without logging in. It is also in the [Wiki](https://github.com/dilandau2001/Dilan.ServiceDiscovery/wiki).
- Settings are now in three parts (gRPC server, this web and certificate), with the same pictures.
- Security: own api keys for specific services (`ServiceApiKeys`), change of the api key without stopping anything (`PreviousApiKey`), limit of login attempts, limit of registered instances (`MaxInstances`), and a warning when the server starts if the .NET runtime is missing important security fixes.
- Performance: the web no longer redraws on every registration, and there is a load test to measure your own machine (`Test/Samples/LoadTest`).
- Fixed the certificate source in Settings: with a pfx file it showed the Windows store, and saving changed it.
- Fixed clients that could wait forever for a server that hangs.
- Fixed the documentation of `UseSecureConnection`: in the library it is `false` by default. The web server enables it in its configuration.

### Check before updating from 1.0.3

- Update the server before the clients that use `GetService` or `CallService`: the 1.0.3 server does not know them. Clients 1.0.3 work with the new server.
- Each call to the server ends after 5 seconds (`RequestTimeoutSeconds`).
- While the server does not answer, `FindService` returns the instances found before instead of an error. Set `CacheMaxAgeSeconds = 0` for the previous behavior.
- Offline instances are removed from the list after one hour (`RemoveOfflineAfterSeconds`, `0` keeps them). At most 10000 instances are accepted (`MaxInstances`).
- Without a web login, only the server machine can enable, disable or clear services, as already happened with the settings. From another one, use the code written in the server log, or enable the login.
- `docker-compose.yml` now requires `API_KEY`, `WEB_USER` and `WEB_PASSWORD` in the `.env` file. They can be empty to disable them.

## Earlier versions

See the [releases](https://github.com/dilandau2001/Dilan.ServiceDiscovery/releases).
