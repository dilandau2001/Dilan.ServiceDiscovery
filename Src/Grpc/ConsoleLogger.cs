using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading;
using Microsoft.Extensions.Logging;

namespace Dilan.GrpcServiceDiscovery.Grpc
{
    /// <summary>
    /// Scope provider class.
    /// Provides for scope to logger.
    /// </summary>
    public sealed class ScopeProvider : IDisposable
    {
        /// <summary>
        /// Gets the scopes.
        /// </summary>
        /// <value>
        /// The scopes.
        /// </value>
        public Queue<string> Scopes { get; }

        /// <summary>
        /// Initializes a new instance of the <see cref="ScopeProvider"/> class.
        /// </summary>
        public ScopeProvider()
        {
            Scopes = new Queue<string>();
        }

        /// <summary>
        /// Pushes the specified state.
        /// </summary>
        /// <param name="state">The state.</param>
        /// <returns></returns>
        public IDisposable Push(string state)
        {
            lock (Scopes)
            {
                Scopes.Enqueue(state);
            }

            return new Scope(this, state);
        }

        /// <summary>
        /// Open scopes from the outermost to the innermost, safe to enumerate while others change them.
        /// </summary>
        internal string[] Snapshot()
        {
            lock (Scopes)
            {
                return Scopes.ToArray();
            }
        }

        /// <summary>
        /// Closes the innermost scope.
        /// </summary>
        public void Dispose()
        {
            lock (Scopes)
            {
                if (Scopes.Any())
                    RemoveAt(Scopes.Count - 1);
            }
        }

        /// <summary>
        /// Closes the most recent scope with this text. Asynchronous calls can close scopes out of order.
        /// </summary>
        private void Remove(string state)
        {
            lock (Scopes)
            {
                var index = Scopes.ToList().LastIndexOf(state);

                if (index >= 0)
                    RemoveAt(index);
            }
        }

        /// <summary>
        /// A queue only removes its first item: rotate it, keeping the order of the rest.
        /// </summary>
        private void RemoveAt(int index)
        {
            var count = Scopes.Count;

            for (var i = 0; i < count; i++)
            {
                var item = Scopes.Dequeue();

                if (i != index)
                    Scopes.Enqueue(item);
            }
        }

        /// <summary>
        /// Handle of one open scope.
        /// </summary>
        private sealed class Scope : IDisposable
        {
            private ScopeProvider _owner;
            private readonly string _state;

            public Scope(ScopeProvider owner, string state)
            {
                _owner = owner;
                _state = state;
            }

            public void Dispose()
            {
                // Disposing twice must not close another scope.
                Interlocked.Exchange(ref _owner, null)?.Remove(_state);
            }
        }
    }

    /// <summary>
    /// Implementation of an ILogger that prints to console.
    /// </summary>
    /// <typeparam name="T"></typeparam>
    public class ConsoleLogger<T> : ILogger<T>
    {
        /// <summary>
        /// Initializes a new instance of the ConsoleLogger class.
        /// </summary>
        public ConsoleLogger()
        {
            _scopeProvider = new ScopeProvider();
        }

        /// <summary>
        /// Scope provider.
        /// </summary>
        private readonly ScopeProvider _scopeProvider;

        #region Implementation of ILogger
        
        /// <summary>
        /// Gets a value indicating whether the logger is enabled.
        /// </summary>
        /// <param name="logLevel"></param>
        /// <returns></returns>
        public bool IsEnabled(LogLevel logLevel) => logLevel != LogLevel.None;

        /// <summary>
        /// Begin a scope. Adds a context to the scope provider.
        /// </summary>
        /// <typeparam name="TState"></typeparam>
        /// <param name="state"></param>
        /// <returns></returns>
        public IDisposable BeginScope<TState>(TState state)
        {
            Console.WriteLine("Begin " + state);
            return _scopeProvider.Push(state.ToString());
        }

        /// <summary>
        /// Prints message to the console.
        /// </summary>
        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception exception, Func<TState, Exception, string> formatter)
        {
            var sb = new StringBuilder();
            sb.Append(GetLogLevelString(logLevel))
                .Append(" [")
                .Append(eventId)
                .Append("] ");

            // Append scopes
            foreach (var scope in _scopeProvider.Snapshot())
            {
                sb.Append(" => ");
                sb.Append(scope);
            }

            if (exception != null)
            {
                sb.Append(exception);
            }
            
            sb.Append(formatter(state, exception));

            try
            {
                Console.WriteLine(sb.ToString());
            }
            catch
            {
                // Ignore all trace errors.
            }
        }

        /// <summary>
        /// Short tag printed for each log level.
        /// </summary>
        private static string GetLogLevelString(LogLevel logLevel)
        {
            switch (logLevel)
            {
                case LogLevel.Trace: return "[VRB]";
                case LogLevel.Debug: return "[DBG]";
                case LogLevel.Information: return "[INF]";
                case LogLevel.Warning: return "[WAR]";
                case LogLevel.Error: return "[ERR]";
                case LogLevel.Critical: return "[CRT]";
            }

            return "[VRB]";
        }

        #endregion
    }
}