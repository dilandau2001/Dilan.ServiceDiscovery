using Dilan.GrpcServiceDiscovery.Grpc;

namespace Dilan.GrpcServiceDiscovery.BlazorServer.Data
{
    /// <summary>
    /// Saves the settings changed from the web and applies to the running server those that allow it.
    /// </summary>
    public sealed class ServerSettings
    {
        private readonly ServiceConfigurationOptions _running;
        private readonly WebAuthenticationOptions _authentication;
        private readonly ServiceDiscoveryServer _server;
        private readonly NetworkSettings _started;
        private readonly SemaphoreSlim _applying = new(1);

        public ServerSettings(
            SettingsStore store,
            ServiceConfigurationOptions running,
            WebAuthenticationOptions authentication,
            ServiceDiscoveryServer server,
            StartupState startup)
        {
            Store = store;
            _running = running;
            _authentication = authentication;
            _server = server;
            _started = startup.Network;
            StartupProblem = startup.Problem;
        }

        /// <summary>
        /// Raised when the login changes, so open pages ask for it again.
        /// </summary>
        public event EventHandler? SecurityChanged;

        /// <summary>
        /// Values saved from the web.
        /// </summary>
        public SettingsStore Store { get; }

        /// <summary>
        /// Why the saved network settings were ignored when starting, or null.
        /// </summary>
        public string? StartupProblem { get; }

        /// <summary>
        /// Network settings as they will be after a restart.
        /// </summary>
        public NetworkSettings SavedNetwork => NetworkSettings.From(Store.Effective());

        /// <summary>
        /// True when saved network settings differ from the ones the server is using.
        /// </summary>
        public bool RestartPending => SavedNetwork != _started;

        /// <summary>
        /// Applies the api key, times, auto discovery and login to the running server.
        /// </summary>
        public async Task ApplyAsync()
        {
            await _applying.WaitAsync();

            try
            {
                var configuration = Store.Effective();
                var saved = new ServiceConfigurationOptions();
                configuration.GetSection(nameof(ServiceConfigurationOptions)).Bind(saved);

                _running.ApiKey = saved.ApiKey ?? string.Empty;
                _running.RefreshTimeInSeconds = saved.RefreshTimeInSeconds;
                _running.TimeOutInSeconds = saved.TimeOutInSeconds;
                _running.RemoveOfflineAfterSeconds = saved.RemoveOfflineAfterSeconds;

                // A new dictionary replaces the old one: GetService may be reading it right now.
                _running.LoadBalancingStrategy = saved.LoadBalancingStrategy;
                _running.LoadBalancingOverrides = new Dictionary<string, LoadBalancingStrategy>(
                    saved.LoadBalancingOverrides, StringComparer.OrdinalIgnoreCase);

                var discoveryChanged = _running.EnableAutoDiscover != saved.EnableAutoDiscover ||
                                       _running.AutoDiscoverMulticastGroup != saved.AutoDiscoverMulticastGroup ||
                                       _running.AutoDiscoverPort != saved.AutoDiscoverPort ||
                                       _running.AutoDiscoverFreq != saved.AutoDiscoverFreq;

                if (discoveryChanged)
                {
                    // The server is hosted by ASP.NET Core, so Stop only stops the announcements.
                    await _server.Stop();
                    _running.EnableAutoDiscover = saved.EnableAutoDiscover;
                    _running.AutoDiscoverMulticastGroup = saved.AutoDiscoverMulticastGroup;
                    _running.AutoDiscoverPort = saved.AutoDiscoverPort;
                    _running.AutoDiscoverFreq = saved.AutoDiscoverFreq;
                    _server.StartAutoDiscovery();
                }

                var stamp = _authentication.Stamp;
                _authentication.CopyFrom(WebAuthenticationOptions.From(configuration));

                if (stamp != _authentication.Stamp)
                {
                    SecurityChanged?.Invoke(this, EventArgs.Empty);
                }
            }
            finally
            {
                _applying.Release();
            }
        }
    }

    /// <summary>
    /// How the server started.
    /// </summary>
    /// <param name="Network">Network settings in use.</param>
    /// <param name="Problem">Why the saved network settings were ignored, or null.</param>
    public sealed record StartupState(NetworkSettings Network, string? Problem);
}
