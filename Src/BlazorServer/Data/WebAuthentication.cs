using System.Security.Claims;
using System.Security.Cryptography;
using System.Text;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Components.Endpoints;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Mvc;

namespace Dilan.GrpcServiceDiscovery.BlazorServer.Data
{
    /// <summary>
    /// Optional single user login for the web. Disabled while there is no user name and password.
    /// The values can change while the server runs.
    /// </summary>
    public class WebAuthenticationOptions
    {
        private const int Iterations = 100_000;

        /// <summary>
        /// Login user name.
        /// </summary>
        public string UserName { get; set; } = string.Empty;

        /// <summary>
        /// Password in clear text, as written in the configuration.
        /// </summary>
        public string Password { get; set; } = string.Empty;

        /// <summary>
        /// Salted hash of the password, as saved from the web.
        /// </summary>
        public string PasswordHash { get; set; } = string.Empty;

        /// <summary>
        /// True when somebody already chose to have a login or not.
        /// </summary>
        public bool SetupDone { get; set; }

        /// <summary>
        /// True until somebody creates the user or chooses to continue without it.
        /// </summary>
        public bool SetupPending => !Enabled && !SetupDone;

        /// <summary>
        /// True when there is a user name and a password.
        /// </summary>
        public bool Enabled => !string.IsNullOrEmpty(UserName) &&
                               (!string.IsNullOrEmpty(Password) || !string.IsNullOrEmpty(PasswordHash));

        /// <summary>
        /// Changes whenever the credentials change. Sessions carry it, so old ones stop being valid.
        /// </summary>
        public string Stamp => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(
            $"{UserName}\n{Password}\n{PasswordHash}")));

        /// <summary>
        /// Reads the "WebAuthentication" section.
        /// </summary>
        public static WebAuthenticationOptions From(IConfiguration configuration) =>
            configuration.GetSection("WebAuthentication").Get<WebAuthenticationOptions>() ?? new WebAuthenticationOptions();

        /// <summary>
        /// Takes the values of another instance.
        /// </summary>
        public void CopyFrom(WebAuthenticationOptions other)
        {
            UserName = other.UserName ?? string.Empty;
            Password = other.Password ?? string.Empty;
            PasswordHash = other.PasswordHash ?? string.Empty;
            SetupDone = other.SetupDone;
        }

        /// <summary>
        /// Checks the credentials typed in the login page.
        /// </summary>
        public bool Verify(string userName, string password)
        {
            if (!Enabled)
                return false;

            var userMatches = AreEqual(userName, UserName);
            bool passwordMatches;

            if (!string.IsNullOrEmpty(PasswordHash))
            {
                var parts = PasswordHash.Split('.');
                passwordMatches = parts.Length == 2 &&
                                  CryptographicOperations.FixedTimeEquals(
                                      Derive(password, Convert.FromBase64String(parts[0])),
                                      Convert.FromBase64String(parts[1]));
            }
            else
            {
                passwordMatches = AreEqual(password, Password);
            }

            return userMatches && passwordMatches;
        }

        /// <summary>
        /// Returns why a new user cannot be created, or null if it can.
        /// </summary>
        public static string? FindProblem(string? userName, string? password, string? repeated)
        {
            if (string.IsNullOrWhiteSpace(userName) || userName.Length > 100 || password is not { Length: >= 8 and <= 200 })
                return "Write a user name and a password of 8 or more characters.";

            return password == repeated ? null : "The two passwords are not the same.";
        }

        /// <summary>
        /// Values to save for a user.
        /// </summary>
        public static Dictionary<string, string> ToSettings(string userName, string password) => new()
        {
            [SettingsKeys.WebUserName] = userName.Trim(),
            [SettingsKeys.WebPassword] = string.Empty,
            [SettingsKeys.WebPasswordHash] = Hash(password),
            [SettingsKeys.SetupDone] = "true"
        };

        /// <summary>
        /// Creates the value to store instead of a password.
        /// </summary>
        public static string Hash(string password)
        {
            var salt = RandomNumberGenerator.GetBytes(16);
            return Convert.ToBase64String(salt) + "." + Convert.ToBase64String(Derive(password, salt));
        }

        private static byte[] Derive(string password, byte[] salt) =>
            Rfc2898DeriveBytes.Pbkdf2(password, salt, Iterations, HashAlgorithmName.SHA256, 32);

        private static bool AreEqual(string received, string expected) =>
            CryptographicOperations.FixedTimeEquals(
                SHA256.HashData(Encoding.UTF8.GetBytes(received)),
                SHA256.HashData(Encoding.UTF8.GetBytes(expected)));
    }

    /// <summary>
    /// Registration and endpoints of the web login.
    /// </summary>
    public static class WebAuthenticationExtensions
    {
        /// <summary>
        /// Authorization policy of the pages: requires a session only while the login is enabled.
        /// </summary>
        public const string Policy = "Web";

        private const string StampClaim = "stamp";

        /// <summary>
        /// Registers cookie authentication. It is always registered so the login can be enabled while running.
        /// </summary>
        /// <param name="builder">Application builder.</param>
        /// <param name="options">Login options.</param>
        /// <param name="keyFolder">Where to keep the keys of the sessions, null for the default of ASP.NET Core.</param>
        public static void AddWebAuthentication(
            this WebApplicationBuilder builder, WebAuthenticationOptions options, string? keyFolder = null)
        {
            // Half configured would silently leave the web open.
            if (string.IsNullOrEmpty(options.UserName) != string.IsNullOrEmpty(options.Password + options.PasswordHash))
            {
                throw new InvalidOperationException("WebAuthentication needs both UserName and Password, or none of them.");
            }

            builder.Services.AddSingleton(options);

            // In a container the default folder is lost with it, and everybody would have to log in again.
            if (keyFolder != null)
            {
                var protection = builder.Services.AddDataProtection()
                    .PersistKeysToFileSystem(new DirectoryInfo(Path.Combine(keyFolder, "session-keys")))
                    .SetApplicationName("Dilan.ServiceDiscovery.Web");

                if (OperatingSystem.IsWindows())
                {
                    protection.ProtectKeysWithDpapi();
                }
            }

            builder.Services
                .AddAuthentication(CookieAuthenticationDefaults.AuthenticationScheme)
                .AddCookie(cookie =>
                {
                    cookie.LoginPath = "/login";
                    cookie.Events.OnValidatePrincipal = context =>
                    {
                        if (context.Principal?.FindFirstValue(StampClaim) != options.Stamp)
                        {
                            context.RejectPrincipal();
                        }

                        return Task.CompletedTask;
                    };
                });

            builder.Services.AddAuthorization(authorization => authorization.AddPolicy(Policy, policy =>
                policy.RequireAssertion(context => !options.Enabled || context.User.Identity?.IsAuthenticated == true)));

            builder.Services.AddCascadingAuthenticationState();
        }

        /// <summary>
        /// Starts a session for the current credentials.
        /// </summary>
        public static Task SignInWebAsync(this HttpContext context, WebAuthenticationOptions options)
        {
            var identity = new ClaimsIdentity(
                new[] { new Claim(ClaimTypes.Name, options.UserName), new Claim(StampClaim, options.Stamp) },
                CookieAuthenticationDefaults.AuthenticationScheme);

            return context.SignInAsync(new ClaimsPrincipal(identity));
        }

        /// <summary>
        /// Sends the visitors to the page that creates the user until it is done. The pages that can be read without
        /// logging in, such as the manual, keep working.
        /// </summary>
        public static void UseFirstSetup(this WebApplication app, WebAuthenticationOptions options)
        {
            app.Use((context, next) =>
            {
                var metadata = context.GetEndpoint()?.Metadata;

                if (options.SetupPending &&
                    metadata?.GetMetadata<ComponentTypeMetadata>() != null &&
                    metadata.GetMetadata<IAllowAnonymous>() == null)
                {
                    context.Response.Redirect("/setup");
                    return Task.CompletedTask;
                }

                return next(context);
            });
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

                if (!options.Verify(userName, password))
                {
                    // Slows down password guessing.
                    await Task.Delay(TimeSpan.FromSeconds(1));
                    return Results.LocalRedirect("/login?error=1&returnUrl=" + Uri.EscapeDataString(target));
                }

                await context.SignInWebAsync(options);

                return Results.LocalRedirect(target);
            });

            app.MapPost("/logout", async (HttpContext context, [FromForm] string? returnUrl) =>
            {
                await context.SignOutAsync();
                return Results.LocalRedirect("/login");
            });
        }
    }
}
