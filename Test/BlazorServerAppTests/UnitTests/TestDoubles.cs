using System.Collections.Concurrent;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using Grpc.Core;

namespace BlazorServerAppTests.UnitTests
{
    /// <summary>
    /// Keeps what was logged so tests can assert on it.
    /// </summary>
    internal sealed class RecordingLogger<T> : ILogger<T>, IDisposable
    {
        public ConcurrentQueue<(LogLevel Level, string Message)> Entries { get; } = new();

        public IDisposable BeginScope<TState>(TState state) where TState : notnull => this;

        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception,
            Func<TState, Exception?, string> formatter) => Entries.Enqueue((logLevel, formatter(state, exception)));

        public bool Has(LogLevel level, string text = "") =>
            Entries.Any(n => n.Level == level && n.Message.Contains(text));

        public void Dispose()
        {
        }
    }

    /// <summary>
    /// The minimum call context needed to invoke the service without a gRPC server.
    /// </summary>
    internal sealed class FakeCallContext : ServerCallContext
    {
        private readonly Metadata _headers = new();
        private readonly string _peer;

        public FakeCallContext(string? apiKey = null, string peer = "peer")
        {
            _peer = peer;
            if (apiKey != null)
                _headers.Add(StaticHelpers.ApiKeyHeader, apiKey);
        }

        protected override string MethodCore => "method";
        protected override string HostCore => "localhost";
        protected override string PeerCore => _peer;
        protected override DateTime DeadlineCore => DateTime.MaxValue;
        protected override Metadata RequestHeadersCore => _headers;
        protected override CancellationToken CancellationTokenCore => CancellationToken.None;
        protected override Metadata ResponseTrailersCore { get; } = new();
        protected override Status StatusCore { get; set; }
        protected override WriteOptions? WriteOptionsCore { get; set; }
        protected override AuthContext AuthContextCore => new(null, new Dictionary<string, List<AuthProperty>>());

        protected override ContextPropagationToken CreatePropagationTokenCore(ContextPropagationOptions? options) =>
            throw new NotSupportedException();

        protected override Task WriteResponseHeadersAsyncCore(Metadata responseHeaders) => Task.CompletedTask;
    }

    /// <summary>
    /// Self signed certificates created for the tests. Nothing is added to the certificate stores.
    /// </summary>
    internal static class TestCertificates
    {
        public const string Password = "test-password";

        public static X509Certificate2 CreateRsa(int keySize = 2048)
        {
            using var rsa = RSA.Create(keySize);
            var request = new CertificateRequest("CN=unit-test", rsa, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
            return request.CreateSelfSigned(DateTimeOffset.Now.AddDays(-1), DateTimeOffset.Now.AddDays(1));
        }

        public static X509Certificate2 CreateEcdsa()
        {
            using var ecdsa = ECDsa.Create();
            var request = new CertificateRequest("CN=unit-test", ecdsa, HashAlgorithmName.SHA256);
            return request.CreateSelfSigned(DateTimeOffset.Now.AddDays(-1), DateTimeOffset.Now.AddDays(1));
        }

        public static byte[] CreatePfx(int keySize = 2048)
        {
            using var certificate = CreateRsa(keySize);
            return certificate.Export(X509ContentType.Pfx, Password);
        }
    }
}
