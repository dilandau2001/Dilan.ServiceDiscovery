using System.Threading.RateLimiting;

namespace Dilan.GrpcServiceDiscovery.BlazorServer.Data
{
    /// <summary>
    /// Protections of the web that do not depend on the login.
    /// </summary>
    public static class WebSecurity
    {
        /// <summary>
        /// Attempts per minute from the same address to log in, unlock or change the settings.
        /// </summary>
        private const int AttemptsPerMinute = 20;

        /// <summary>
        /// Limits how many passwords or codes can be tried.
        /// </summary>
        public static void AddWebSecurity(this WebApplicationBuilder builder)
        {
            builder.Services.AddRateLimiter(limiter =>
            {
                limiter.RejectionStatusCode = StatusCodes.Status429TooManyRequests;
                limiter.GlobalLimiter = PartitionedRateLimiter.Create<HttpContext, string>(context =>
                {
                    var path = context.Request.Path;

                    return HttpMethods.IsPost(context.Request.Method) &&
                           (path.StartsWithSegments("/login") || path.StartsWithSegments("/setup") || path.StartsWithSegments("/settings"))
                        ? RateLimitPartition.GetFixedWindowLimiter(
                            context.Connection.RemoteIpAddress?.ToString() ?? string.Empty,
                            _ => new FixedWindowRateLimiterOptions { PermitLimit = AttemptsPerMinute, Window = TimeSpan.FromMinutes(1) })
                        : RateLimitPartition.GetNoLimiter(string.Empty);
                });
            });
        }

        /// <summary>
        /// Adds the limit of attempts and the headers that stop other sites from embedding this one.
        /// </summary>
        public static void UseWebSecurity(this WebApplication app)
        {
            app.Use((context, next) =>
            {
                var headers = context.Response.Headers;
                headers.XContentTypeOptions = "nosniff";
                headers.XFrameOptions = "DENY";
                headers["Referrer-Policy"] = "same-origin";
                return next(context);
            });
            app.UseRateLimiter();
        }
    }
}
