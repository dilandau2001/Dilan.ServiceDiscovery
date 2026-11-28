using System.Security.Claims;
using System.Security.Cryptography;
using System.Text;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Mvc;

namespace Dilan.GrpcServiceDiscovery.BlazorServer.Data
{
    /// <summary>
    /// Optional single user login for the web. Disabled while user name and password are empty.
    /// </summary>
    public class WebAuthenticationOptions
    {
        /// <summary>
        /// Login user name.
        /// </summary>
        public string UserName { get; set; } = string.Empty;

        /// <summary>
        /// Login password.
        /// </summary>
        public string Password { get; set; } = string.Empty;

        /// <summary>
        /// True when both user name and password are configured.
        /// </summary>
        public bool Enabled => !string.IsNullOrEmpty(UserName) && !string.IsNullOrEmpty(Password);
    }

    /// <summary>
    /// Registration and endpoints of the web login.
    /// </summary>
    public static class WebAuthenticationExtensions
    {
        /// <summary>
        /// Reads the "WebAuthentication" section and registers cookie authentication if it is enabled.
        /// </summary>
        /// <param name="builder">Application builder.</param>
        /// <returns>The options read.</returns>
        public static WebAuthenticationOptions AddWebAuthentication(this WebApplicationBuilder builder)
        {
            var options = builder.Configuration.GetSection("WebAuthentication").Get<WebAuthenticationOptions>()
                          ?? new WebAuthenticationOptions();

            // Half configured would silently leave the web open.
            if (string.IsNullOrEmpty(options.UserName) != string.IsNullOrEmpty(options.Password))
            {
                throw new InvalidOperationException("WebAuthentication needs both UserName and Password, or none of them.");
            }

            builder.Services.AddSingleton(options);

            if (options.Enabled)
            {
                builder.Services
                    .AddAuthentication(CookieAuthenticationDefaults.AuthenticationScheme)
                    .AddCookie(cookie => cookie.LoginPath = "/login");
                builder.Services.AddAuthorization();
                builder.Services.AddCascadingAuthenticationState();
            }

            return options;
        }

        /// <summary>
        /// Maps the /login and /logout endpoints.
        /// </summary>
        /// <param name="app">The application.</param>
        /// <param name="options">Login options.</param>
        public static void MapWebAuthentication(this WebApplication app, WebAuthenticationOptions options)
        {
            // [FromForm] parameters make the antiforgery middleware validate the request.
            app.MapPost("/login", async (
                HttpContext context,
                [FromForm] string userName,
                [FromForm] string password,
                [FromForm] string? returnUrl) =>
            {
                // Only local paths, so the login cannot be used to redirect to other sites.
                var target = returnUrl is ['/', ..] && !returnUrl.StartsWith("//") && !returnUrl.StartsWith("/\\")
                    ? returnUrl
                    : "/";

                if (!(AreEqual(userName, options.UserName) & AreEqual(password, options.Password)))
                {
                    // Slows down password guessing.
                    await Task.Delay(TimeSpan.FromSeconds(1));
                    return Results.LocalRedirect("/login?error=1&returnUrl=" + Uri.EscapeDataString(target));
                }

                var identity = new ClaimsIdentity(
                    new[] { new Claim(ClaimTypes.Name, userName) },
                    CookieAuthenticationDefaults.AuthenticationScheme);
                await context.SignInAsync(new ClaimsPrincipal(identity));

                return Results.LocalRedirect(target);
            });

            app.MapPost("/logout", async (HttpContext context, [FromForm] string? returnUrl) =>
            {
                await context.SignOutAsync();
                return Results.LocalRedirect("/login");
            });
        }

        /// <summary>
        /// Compares secrets in constant time.
        /// </summary>
        private static bool AreEqual(string received, string expected) =>
            CryptographicOperations.FixedTimeEquals(
                SHA256.HashData(Encoding.UTF8.GetBytes(received)),
                SHA256.HashData(Encoding.UTF8.GetBytes(expected)));
    }
}
