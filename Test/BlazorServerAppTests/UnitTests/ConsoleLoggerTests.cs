namespace BlazorServerAppTests.UnitTests
{
    /// <summary>
    /// The console is shared by the whole process: these tests cannot run beside others.
    /// </summary>
    [CollectionDefinition(nameof(ConsoleCollection), DisableParallelization = true)]
    public class ConsoleCollection
    {
    }

    [Collection(nameof(ConsoleCollection))]
    public sealed class ConsoleLoggerTests : IDisposable
    {
        private readonly TextWriter _original = Console.Out;
        private readonly StringWriter _output = new();
        private readonly ConsoleLogger<ConsoleLoggerTests> _sut = new();

        public ConsoleLoggerTests() => Console.SetOut(_output);

        private string Write(LogLevel level, Exception? exception = null)
        {
            _output.GetStringBuilder().Clear();
            _sut.Log(level, new EventId(7), "message", exception, (state, _) => state);
            return _output.ToString();
        }

        [Theory]
        [InlineData(LogLevel.Trace, "[VRB]")]
        [InlineData(LogLevel.Debug, "[DBG]")]
        [InlineData(LogLevel.Information, "[INF]")]
        [InlineData(LogLevel.Warning, "[WAR]")]
        [InlineData(LogLevel.Error, "[ERR]")]
        [InlineData(LogLevel.Critical, "[CRT]")]
        [InlineData(LogLevel.None, "[VRB]")]
        public void EachLevelHasItsTag(LogLevel level, string tag)
        {
            var line = Write(level);

            Assert.StartsWith(tag + " [7] ", line);
            Assert.Contains("message", line);
            Assert.Equal(level != LogLevel.None, _sut.IsEnabled(level));
        }

        [Fact]
        public void ScopeIsPrintedWhileItIsOpen()
        {
            using (_sut.BeginScope("my-scope"))
            {
                Assert.Contains("Begin my-scope", _output.ToString());
                Assert.Contains("=> my-scope", Write(LogLevel.Information));
            }

            Assert.DoesNotContain("my-scope", Write(LogLevel.Information));
        }

        [Fact]
        public void ExceptionIsPrinted()
        {
            var line = Write(LogLevel.Error, new InvalidOperationException("boom"));

            Assert.Contains("InvalidOperationException: boom", line);
        }

        [Fact]
        public void DisposingAnEmptyScopeProviderDoesNothing()
        {
            using var provider = new ScopeProvider();

            provider.Dispose();

            Assert.Empty(provider.Scopes);
        }

        [Fact]
        public void ClosingANestedScopeKeepsTheOuterOne()
        {
            using var outer = _sut.BeginScope("outer");

            using (_sut.BeginScope("inner"))
            {
                Assert.Contains("=> outer => inner", Write(LogLevel.Information));
            }

            var line = Write(LogLevel.Information);
            Assert.Contains("=> outer", line);
            Assert.DoesNotContain("inner", line);
        }

        [Fact]
        public void ScopesClosedOutOfOrderRemoveTheirOwnEntry()
        {
            // Asynchronous calls can finish in a different order than they started.
            var first = _sut.BeginScope("first");
            var second = _sut.BeginScope("second");

            first.Dispose();
            first.Dispose();
            var line = Write(LogLevel.Information);

            Assert.Contains("=> second", line);
            Assert.DoesNotContain("first", line);

            second.Dispose();
            Assert.DoesNotContain("=>", Write(LogLevel.Information));
        }

        [Fact]
        public void LoggingWhileOtherThreadsOpenScopesDoesNotThrow()
        {
            Console.SetOut(TextWriter.Null);

            Parallel.For(0, 5000, i =>
            {
                using (_sut.BeginScope("scope " + i % 7))
                {
                    _sut.Log(LogLevel.Information, new EventId(1), "message", null, (state, _) => state);
                }
            });

            Console.SetOut(_output);
            Assert.DoesNotContain("=>", Write(LogLevel.Information));
        }

        public void Dispose()
        {
            Console.SetOut(_original);
            _output.Dispose();
        }
    }
}
