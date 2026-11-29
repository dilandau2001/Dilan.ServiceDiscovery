using System.Net;
using System.Security.Cryptography;
using Microsoft.AspNetCore.DataProtection;

namespace Dilan.GrpcServiceDiscovery.BlazorServer.Data
{
    /// <summary>
    /// Decides who can change the settings. With login: whoever is logged in. Without login: the server machine
    /// itself, or who types the code written in the server log (needed in Docker, where nobody is "local").
    /// </summary>
    public sealed class SettingsAccess
    {
        private const string CookieName = "settings-access";

        private readonly WebAuthenticationOptions _authentication;
        private readonly IDataProtector _protector;

        public SettingsAccess(WebAuthenticationOptions authentication, IDataProtectionProvider protection)
        {
            _authentication = authentication;
            _protector = protection.CreateProtector(CookieName);
        }

        /// <summary>
        /// Code that unlocks the settings from another machine. Changes on every start.
        /// </summary>
        public string SetupCode { get; } = Convert.ToHexString(RandomNumberGenerator.GetBytes(6));

        /// <summary>
        /// True when the request can change the settings.
        /// </summary>
        public bool CanEdit(HttpContext context)
        {
            if (_authentication.Enabled)
                return context.User.Identity?.IsAuthenticated == true;

            return IsLocal(context) || HasUnlockCookie(context);
        }

        /// <summary>
        /// Remembers in the browser that the right code was typed. False if the code is wrong.
        /// </summary>
        public bool TryUnlock(HttpContext context, string? code)
        {
            if (!string.Equals(code?.Trim(), SetupCode, StringComparison.OrdinalIgnoreCase))
                return false;

            context.Response.Cookies.Append(CookieName, _protector.Protect(SetupCode), new CookieOptions
            {
                HttpOnly = true,
                SameSite = SameSiteMode.Strict,
                Secure = context.Request.IsHttps,
                MaxAge = TimeSpan.FromHours(1)
            });

            return true;
        }

        /// <summary>
        /// The Host header is checked too: otherwise a malicious site whose name resolves to 127.0.0.1
        /// could reach the settings through the browser.
        /// </summary>
        private static bool IsLocal(HttpContext context) =>
            context.Connection.RemoteIpAddress is { } address && IPAddress.IsLoopback(address) &&
            context.Request.Host.Host is "localhost" or "127.0.0.1" or "[::1]";

        private bool HasUnlockCookie(HttpContext context)
        {
            if (!context.Request.Cookies.TryGetValue(CookieName, out var value))
                return false;

            try
            {
                return _protector.Unprotect(value) == SetupCode;
            }
            catch (CryptographicException)
            {
                return false;
            }
        }
    }
}
