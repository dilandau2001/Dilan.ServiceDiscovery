namespace Dilan.GrpcServiceDiscovery.SampleClient1;

/// <summary>
/// Command line settings of the sample.
/// </summary>
internal sealed class SampleSettings
{
    /// <summary>
    /// Text shown with --help.
    /// </summary>
    public const string Help = """
        Options:
          --name <text>                 Service name (asked if missing)
          --callback-port <port>        Port where this service listens (asked if missing)
          --scope <text>                Scope or environment of the service (default: End1)
          --host <name|ip>              Discovery server (default: localhost)
          --discover                    Find the server by auto discovery instead of --host
          --port <port>                 Discovery server gRPC port (default: 6000)
          --no-tls                      Connect without TLS
          --allow-invalid-certificate   Accept untrusted certificates (testing only)
          --api-key <key>               Api key, or the SERVICE_DISCOVERY_API_KEY environment variable
          --weight <1-10000>            Capacity of this instance for weighted load balancing (default: 1)
          --verbose                     Show all the library traces
        """;

    public string? Name { get; private set; }

    public int? CallbackPort { get; private set; }

    public string Scope { get; private set; } = "End1";

    /// <summary>
    /// Empty means auto discovery.
    /// </summary>
    public string Host { get; private set; } = "localhost";

    public int Port { get; private set; } = 6000;

    public bool UseTls { get; private set; } = true;

    public bool AllowInvalidCertificate { get; private set; }

    public string ApiKey { get; private set; } = Environment.GetEnvironmentVariable("SERVICE_DISCOVERY_API_KEY") ?? string.Empty;

    public bool Verbose { get; private set; }

    public int Weight { get; private set; } = 1;

    public bool ShowHelp { get; private set; }

    /// <summary>
    /// Reads the command line.
    /// </summary>
    /// <exception cref="ArgumentException">Unknown option or wrong value.</exception>
    public static SampleSettings Parse(string[] args)
    {
        var settings = new SampleSettings();

        for (var i = 0; i < args.Length; i++)
        {
            var option = args[i];

            string Value() => i + 1 < args.Length && !args[i + 1].StartsWith("--")
                ? args[++i]
                : throw new ArgumentException($"Option {option} needs a value.");

            int PortValue() => TryParsePort(Value(), out var port)
                ? port
                : throw new ArgumentException($"Option {option} needs a port between 1 and 65535.");

            switch (option)
            {
                case "--name": settings.Name = Value(); break;
                case "--callback-port": settings.CallbackPort = PortValue(); break;
                case "--scope": settings.Scope = Value(); break;
                case "--host": settings.Host = Value(); break;
                case "--discover": settings.Host = string.Empty; break;
                case "--port": settings.Port = PortValue(); break;
                case "--no-tls": settings.UseTls = false; break;
                case "--allow-invalid-certificate": settings.AllowInvalidCertificate = true; break;
                case "--api-key": settings.ApiKey = Value(); break;
                case "--verbose": settings.Verbose = true; break;
                case "--weight":
                    settings.Weight = int.TryParse(Value(), out var weight) && weight is >= 1 and <= 10000
                        ? weight
                        : throw new ArgumentException("Option --weight needs a number between 1 and 10000.");
                    break;
                case "--help": settings.ShowHelp = true; break;
                default: throw new ArgumentException($"Unknown option {option}.");
            }
        }

        return settings;
    }

    /// <summary>
    /// True when the text is a valid port number.
    /// </summary>
    public static bool TryParsePort(string text, out int port) =>
        int.TryParse(text, out port) && port is > 0 and <= 65535;
}
