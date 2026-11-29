using System.Security.Cryptography;
using System.Text.Json;
using Microsoft.AspNetCore.DataProtection;

namespace Dilan.GrpcServiceDiscovery.BlazorServer.Data
{
    /// <summary>
    /// Settings changed from the web. They are kept in their own file and override the configuration files,
    /// while environment variables and command line arguments override them.
    /// </summary>
    public sealed class SettingsStore
    {
        private const string FileName = "web-settings.json";

        private readonly IConfiguration _configuration;
        private readonly IConfiguration _locking;
        private readonly IDataProtector _protector;
        private readonly Dictionary<string, string> _values;
        private readonly HashSet<string> _ignored = new(StringComparer.OrdinalIgnoreCase);
        private readonly object _sync = new();

        /// <summary>
        /// Loads the settings file if it exists.
        /// </summary>
        /// <param name="configuration">The application configuration.</param>
        /// <param name="locking">Sources that win over the web: environment variables and command line.</param>
        /// <param name="folder">Folder of the settings file.</param>
        /// <exception cref="InvalidOperationException">The file cannot be read or its secrets decrypted.</exception>
        public SettingsStore(IConfiguration configuration, IConfiguration locking, string folder)
        {
            _configuration = configuration;
            _locking = locking;
            FilePath = Path.Combine(folder, FileName);
            _protector = CreateProtector(Path.Combine(folder, "keys"));
            _values = Load();
        }

        /// <summary>
        /// Full path of the settings file.
        /// </summary>
        public string FilePath { get; }

        /// <summary>
        /// True when an environment variable or argument sets the key, so the web cannot change it.
        /// Empty values do not count.
        /// </summary>
        public bool IsLocked(string key)
        {
            // User name and password only make sense together.
            if (key is SettingsKeys.WebUserName or SettingsKeys.WebPassword or SettingsKeys.WebPasswordHash)
            {
                return !string.IsNullOrEmpty(_locking[SettingsKeys.WebUserName]) ||
                       !string.IsNullOrEmpty(_locking[SettingsKeys.WebPassword]);
            }

            return !string.IsNullOrEmpty(_locking[key]);
        }

        /// <summary>
        /// The configuration with the web settings applied.
        /// </summary>
        public IConfiguration Effective()
        {
            lock (_sync)
            {
                var overrides = _values
                    .Where(n => !_ignored.Contains(n.Key) && !IsLocked(n.Key))
                    .ToDictionary(n => n.Key, n => (string?)n.Value);

                return new ConfigurationBuilder()
                    .AddConfiguration(_configuration)
                    .AddInMemoryCollection(overrides)
                    .Build();
            }
        }

        /// <summary>
        /// True when any of the keys has been set from the web.
        /// </summary>
        public bool IsSet(params string[] keys)
        {
            lock (_sync)
            {
                return keys.Any(_values.ContainsKey);
            }
        }

        /// <summary>
        /// Stores new values. Locked keys are skipped.
        /// </summary>
        public void Set(IReadOnlyDictionary<string, string> changes)
        {
            lock (_sync)
            {
                foreach (var change in changes.Where(n => !IsLocked(n.Key)))
                {
                    _values[change.Key] = change.Value;
                    _ignored.Remove(change.Key);
                }

                Save();
            }
        }

        /// <summary>
        /// Removes values, so the configuration files apply again.
        /// </summary>
        public void Reset(params string[] keys)
        {
            lock (_sync)
            {
                foreach (var key in keys)
                {
                    _values.Remove(key);
                    _ignored.Remove(key);
                }

                Save();
            }
        }

        /// <summary>
        /// Stops applying some values until the next start, without removing them from the file.
        /// </summary>
        public void Ignore(params string[] keys)
        {
            lock (_sync)
            {
                _ignored.UnionWith(keys);
            }
        }

        /// <summary>
        /// Encryption keys live next to the file, protected with DPAPI on Windows.
        /// </summary>
        private static IDataProtector CreateProtector(string keyFolder) =>
            DataProtectionProvider
                .Create(new DirectoryInfo(keyFolder), builder =>
                {
                    builder.SetApplicationName("Dilan.ServiceDiscovery.Settings");

                    if (OperatingSystem.IsWindows())
                    {
                        builder.ProtectKeysWithDpapi();
                    }
                })
                .CreateProtector("settings");

        private Dictionary<string, string> Load()
        {
            var values = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

            if (!File.Exists(FilePath))
                return values;

            try
            {
                var stored = JsonSerializer.Deserialize<Dictionary<string, string>>(File.ReadAllText(FilePath))!;

                foreach (var pair in stored)
                {
                    values[pair.Key] = IsSecret(pair.Key) && pair.Value.Length > 0
                        ? _protector.Unprotect(pair.Value)
                        : pair.Value;
                }
            }
            catch (Exception e) when (e is JsonException or CryptographicException or IOException)
            {
                // Starting without these settings could silently remove the api key or the login.
                throw new InvalidOperationException(
                    $"Cannot read the web settings in '{FilePath}'. Delete the file to start with the configuration files only.", e);
            }

            return values;
        }

        private void Save()
        {
            var stored = _values.ToDictionary(
                n => n.Key,
                n => IsSecret(n.Key) && n.Value.Length > 0 ? _protector.Protect(n.Value) : n.Value);

            Directory.CreateDirectory(Path.GetDirectoryName(FilePath)!);

            // Written aside and moved, so an interruption cannot leave a broken file.
            var temporary = FilePath + ".tmp";
            File.WriteAllText(temporary, JsonSerializer.Serialize(stored, new JsonSerializerOptions { WriteIndented = true }));
            File.Move(temporary, FilePath, true);
        }

        private static bool IsSecret(string key) => SettingsKeys.Secrets.Contains(key, StringComparer.OrdinalIgnoreCase);
    }
}
