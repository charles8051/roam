using Xunit;

namespace Roam.UnitTests;

public sealed class OneShotEchoTests
{
    [Fact]
    public async Task EchoReceivesEveryCapturedLine()
    {
        var stdOut = new List<string>();
        var stdErr = new List<string>();

        var result = await ProcessRunner.RunProcessAsync("git", ["--version"], echo: new OutputEcho(stdOut.Add, stdErr.Add));

        Assert.Equal(0, result.ExitCode);
        Assert.StartsWith("git version", Assert.Single(stdOut));
        Assert.Equal(stdOut[0] + "\n", result.StdOut);
        Assert.Empty(stdErr);
    }

    [Theory]
    [InlineData("Warning: Permanently added 'box' (ED25519) to the list of known hosts.", true)]
    [InlineData("** This session may be vulnerable to a store-now-decrypt-later quantum attack.", true)]
    [InlineData("Failed: 1, Passed: 2", false)]
    [InlineData("", false)]
    public void OnlySshWarningsAreLeftOutOfTheEcho(string line, bool expected)
        => Assert.Equal(expected, SshOutputLines.IsSshDiagnostic(line));
}
