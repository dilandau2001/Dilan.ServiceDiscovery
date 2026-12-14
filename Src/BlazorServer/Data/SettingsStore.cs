using System.Security.Cryptography;
using System.Text.Json;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.Extensions.Configuration;

namespace Dilan.GrpcServiceDiscovery.BlazorServer.Data
{
    /// <summary>
    /// Settings changed from the web. They are kept in their own file and override the configuration files,
    /// while environment variables and command line arguments override them.
    /// </summary>
    public sealed class SettingsStore
    {
        /// <summary>
        /// Name of the settings file.
        /// </summary>
        public const string FileName = "web-settings.json";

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
        /// Checks that the settings can be saved. Otherwise it would be discovered later, when somebody changes them.
        /// </summary>
        /// <exception cref="InvalidOperationException">The folder cannot be written.</exception>
        public static void CheckFolder(string folder)
        {
            try
            {
                Directory.CreateDirectory(folder);
                File.Create(Path.Combine(folder, ".check"), 1, FileOptions.DeleteOnClose).Dispose();
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                throw new InvalidOperationException(
                    $"Cannot write in '{folder}', where the settings are kept. Give write permission to the user of the server" +
                    (OperatingSystem.IsWindows() ? "." : $" (in Docker, user {Environment.GetEnvironmentVariable("APP_UID")}) or use a Docker volume."), e);
            }
        }

        /// <summary>
        /// Folder of the settings file and the certificates.
        /// </summary>
        public string Folder => Path.GetDirectoryName(Path.GetFullPath(FilePath))!;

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
                return Build(_values.Where(n => !_ignored.Contains(n.Key)));
            }
        }

        /// <summary>
        /// The configuration as it would be after <see cref="Replace"/>, to check it before saving.
        /// </summary>
        public IConfiguration Preview(string[] keys, IReadOnlyDictionary<string, string> changes)
        {
            lock (_sync)
            {
                return Build(Merge(keys, changes));
            }
        }

        /// <summary>
        /// Stores the values of a group of settings. The ones missing in changes go back to the configuration files,
        /// except a certificate password that was not typed again. Forgets also the ignored values: what was checked
        /// did not include them, so they must not come back in the next start.
        /// </summary>
        public void Replace(string[] keys, IReadOnlyDictionary<string, string> changes)
        {
            lock (_sync)
            {
                var merged = Merge(keys, changes);
                _values.Clear();

                foreach (var pair in merged)
                    _values[pair.Key] = pair.Value;

                _ignored.Clear();
                Save();
            }
        }

        private Dictionary<string, string> Merge(string[] keys, IReadOnlyDictionary<string, string> changes)
        {
            var merged = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

            foreach (var pair in _values)
            {
                var keepPassword = pair.Key == SettingsKeys.CertificatePassword && changes.Count > 0;

                if (!_ignored.Contains(pair.Key) && (!keys.Contains(pair.Key, StringComparer.OrdinalIgnoreCase) || keepPassword))
                    merged[pair.Key] = pair.Value;
            }

            // Locked values keep what the environment says, whatever was posted.
            foreach (var pair in changes.Where(n => !IsLocked(n.Key)))
                merged[pair.Key] = pair.Value;

            return merged;
        }

        private IConfiguration Build(IEnumerable<KeyValuePair<string, string>> values) =>
            new ConfigurationBuilder()
                .AddConfiguration(_configuration)
                .AddInMemoryCollection(values.Where(n => !IsLocked(n.Key)).ToDictionary(n => n.Key, n => (string?)n.Value))
                .Build();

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
