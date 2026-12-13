namespace Dilan.GrpcServiceDiscovery.BlazorServer.Data
{
    /// <summary>
    /// Detects ASP.NET Core runtimes without known security fixes.
    /// </summary>
    public static class RuntimeSecurity
    {
        /// <summary>
        /// First version of each major with the security fixes of December 2026. Update it when new fixes
        /// affect this server.
        /// </summary>
        private static readonly Version[] Patched = { new(10, 0, 16), new(11, 0, 1) };

        /// <summary>
        /// Returns why the runtime should be updated, or null if it has the fixes or its version is unknown.
        /// </summary>
        /// <param name="informationalVersion">Version of the ASP.NET Core assemblies, such as 10.0.16+commit.</param>
        public static string? FindProblem(string? informationalVersion)
        {
            // Previews (11.0.0-rc.1) count as their final version.
            if (!Version.TryParse(informationalVersion?.Split('+', '-')[0], out var version))
                return null;

            var required = Patched.FirstOrDefault(n => n.Major == version.Major);

            if (required == null || version >= required)
                return null;

            return $"ASP.NET Core {version} does not have the security fixes of December 2026, including " +
                   "CVE-2026-133296 (denial of service in Kestrel HTTP/2, used by the gRPC port). " +
                   $"Update the runtime to {required} or later.";
        }
    }
}
