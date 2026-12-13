using System.Security.Cryptography;
using System.Text;
using Dilan.GrpcServiceDiscovery.Grpc;
using OpenTelemetry.Metrics;

namespace Dilan.GrpcServiceDiscovery.BlazorServer.Data
{
    /// <summary>
    /// Endpoints for monitoring: /metrics in Prometheus format and /healthz.
    /// </summary>
    public static class WebMetrics
    {
        /// <summary>
        /// Path of the metrics.
        /// </summary>
        public const string MetricsPath = "/metrics";

        /// <summary>
        /// Path that answers 200 while the server is running.
        /// </summary>
        public const string HealthPath = "/healthz";

        /// <summary>
        /// Registers the health check and the metrics of the discovery, the web server and the .NET runtime.
        /// </summary>
        public static void AddWebMetrics(this WebApplicationBuilder builder)
        {
            builder.Services.AddHealthChecks();

            builder.Services.AddOpenTelemetry().WithMetrics(metrics => metrics
                .AddMeter(
                    DiscoveryMetrics.MeterName,
                    "Microsoft.AspNetCore.Hosting",
                    "Microsoft.AspNetCore.Server.Kestrel",
                    "System.Runtime")
                // A search takes microseconds and the default buckets start at 5 milliseconds.
                .AddView(DiscoveryMetrics.ServerLookupDuration, new ExplicitBucketHistogramConfiguration
                {
                    Boundaries = new[] { 0.00001, 0.000025, 0.00005, 0.0001, 0.00025, 0.0005, 0.001, 0.0025, 0.005, 0.01, 0.05, 0.1, 0.5 }
                })
                .AddPrometheusExporter());
        }

        /// <summary>
        /// Maps both endpoints. The metrics contain names and addresses of services, so they need the token or,
        /// without a token, the same permission as the web pages. The health has no information and is always open.
        /// </summary>
        /// <param name="app">The application.</param>
        /// <param name="authentication">Login options of the web.</param>
        /// <param name="token">Bearer token for /metrics, empty if there is none.</param>
        public static void MapWebMetrics(this WebApplication app, WebAuthenticationOptions authentication, string? token)
        {
            app.UseWhen(context => context.Request.Path.StartsWithSegments(MetricsPath), metrics => metrics.Use((context, next) =>
            {
                var signedIn = context.User.Identity?.IsAuthenticated == true;
                var open = string.IsNullOrEmpty(token) && !authentication.Enabled;

                if (open || signedIn || HasToken(context.Request, token))
                    return next(context);

                // 401 instead of the redirection to the login page, which a monitoring system cannot use.
                context.Response.StatusCode = StatusCodes.Status401Unauthorized;
                context.Response.Headers.WWWAuthenticate = "Bearer";
                return Task.CompletedTask;
            }));

            app.MapPrometheusScrapingEndpoint(MetricsPath);
            app.MapHealthChecks(HealthPath);
        }

        private static bool HasToken(HttpRequest request, string? token)
        {
            const string prefix = "Bearer ";
            var header = request.Headers.Authorization.ToString();

            return !string.IsNullOrEmpty(token) &&
                   header.StartsWith(prefix, StringComparison.OrdinalIgnoreCase) &&
                   CryptographicOperations.FixedTimeEquals(
                       SHA256.HashData(Encoding.UTF8.GetBytes(header[prefix.Length..].Trim())),
                       SHA256.HashData(Encoding.UTF8.GetBytes(token)));
        }
    }
}
