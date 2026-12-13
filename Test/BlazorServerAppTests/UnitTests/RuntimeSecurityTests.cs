using Dilan.GrpcServiceDiscovery.BlazorServer.Data;

namespace BlazorServerAppTests.UnitTests
{
    public class RuntimeSecurityTests
    {
        [Theory]
        [InlineData("10.0.15+abc", "10.0.16")]
        [InlineData("10.0.0", "10.0.16")]
        [InlineData("11.0.0+abc", "11.0.1")]
        [InlineData("11.0.0-rc.1.1234+abc", "11.0.1")]
        public void Old_runtime_is_reported_with_the_version_to_install(string version, string required)
        {
            Assert.Contains($"Update the runtime to {required} or later", RuntimeSecurity.FindProblem(version));
        }

        [Theory]
        [InlineData("10.0.16+abc")]
        [InlineData("10.0.17")]
        [InlineData("10.1.0")]
        [InlineData("11.0.1+abc")]
        [InlineData("12.0.0")]
        [InlineData("")]
        [InlineData("unknown")]
        [InlineData(null)]
        public void Patched_or_unknown_runtime_is_not_reported(string? version)
        {
            Assert.Null(RuntimeSecurity.FindProblem(version));
        }
    }
}
