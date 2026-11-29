using Dilan.GrpcServiceDiscovery.Grpc;
using Microsoft.Extensions.Logging;

namespace Dilan.GrpcServiceDiscovery.SampleClient1;

/// <summary>
/// The library ConsoleLogger prints every trace, which hides the sample output. This one filters by level.
/// </summary>
internal sealed class LevelLogger<T> : ILogger<T>
{
    private readonly LogLevel _minimum;
    private readonly ConsoleLogger<T> _console = new();

    public LevelLogger(LogLevel minimum) => _minimum = minimum;

    // Scopes are only printed when everything is shown, ConsoleLogger writes a line for each one.
    public IDisposable? BeginScope<TState>(TState state) where TState : notnull =>
        _minimum == LogLevel.Trace ? _console.BeginScope(state) : null;

    public bool IsEnabled(LogLevel logLevel) => logLevel >= _minimum;

    public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
    {
        if (!IsEnabled(logLevel))
            return;

        if (_minimum == LogLevel.Trace)
        {
            _console.Log(logLevel, eventId, state, exception, formatter!);
        }
        else
        {
            Console.WriteLine($"[{logLevel}] {formatter(state, exception)}");
        }
    }
}
