using Xunit;

namespace Roam.UnitTests;

public sealed class GlobalFlagTests
{
    public static TheoryData<string[], CliOptions> Flags => new()
    {
        { ["-f", "other.yaml"], new CliOptions("other.yaml", false, false, null, false) },
        { ["--roamfile", "other.yaml"], new CliOptions("other.yaml", false, false, null, false) },
        { ["-v"], new CliOptions(null, true, false, null, false) },
        { ["--verbose"], new CliOptions(null, true, false, null, false) },
        { ["-q"], new CliOptions(null, false, true, null, false) },
        { ["--quiet"], new CliOptions(null, false, true, null, false) },
        { ["--log-file", "roam.jsonl"], new CliOptions(null, false, false, "roam.jsonl", false) },
        { ["--no-color"], new CliOptions(null, false, false, null, true) },
    };

    [Theory]
    [MemberData(nameof(Flags))]
    public void FlagIsAcceptedBeforeAndAfterTheCommand(string[] flag, CliOptions expected)
    {
        string[][] invocations =
        [
            [.. flag, "run", "kiosk"],
            ["run", .. flag, "kiosk"],
            ["run", "kiosk", .. flag],
        ];

        foreach (var args in invocations)
        {
            var command = CliProgram.Parse(args, out var cli);

            Assert.Equal("run", command.Name);
            Assert.Equal(["kiosk"], command.Arguments);
            Assert.Equal(expected, cli);
        }
    }

    [Fact]
    public void FlagsInBothPositionsAreCombined()
    {
        var command = CliProgram.Parse(["-f", "other.yaml", "run", "kiosk", "--no-color", "--target", "laptop"], out var cli);

        Assert.Equal(new CliOptions("other.yaml", false, false, null, true), cli);
        Assert.Equal("laptop", command.GetOption("target"));
    }

    [Theory]
    [InlineData("-v", "-q", "run", "kiosk")]
    [InlineData("run", "kiosk", "-v", "-q")]
    [InlineData("-v", "run", "kiosk", "-q")]
    [InlineData("-q", "run", "kiosk", "--verbose")]
    public void VerboseWithQuietIsUsageError(params string[] args)
    {
        var error = Assert.Throws<RoamException>(() => CliProgram.Parse(args, out _));

        Assert.Equal(ExitCode.Usage, error.ExitCode);
        Assert.Contains("mutually exclusive", error.Message);
    }

    [Theory]
    [InlineData("-f")]
    [InlineData("--log-file")]
    public void FlagWithoutValueAfterTheCommandIsUsageError(string flag)
    {
        var error = Assert.Throws<RoamException>(() => CliProgram.Parse(["run", "kiosk", flag], out _));

        Assert.Equal(ExitCode.Usage, error.ExitCode);
        Assert.Equal($"missing value for {flag}", error.Message);
    }

    [Fact]
    public void SubcommandOptionValueIsNotReadAsGlobalFlag()
    {
        var command = CliProgram.Parse(["diag", "kiosk", "--since", "-q"], out var cli);

        Assert.Equal("-q", command.GetOption("since"));
        Assert.False(cli.Quiet);
    }
}
