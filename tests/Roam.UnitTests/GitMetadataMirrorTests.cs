using Xunit;

namespace Roam.UnitTests;

public sealed class GitMetadataMirrorTests
{
    private static readonly GitMetadata Metadata = new(
        "1111111111111111111111111111111111111111",
        "feature/it's",
        "https://github.com/example/app.git",
        ConvertsLineEndings: true,
        ["2222222222222222222222222222222222222222 refs/tags/v1.0.0"]);

    [Theory]
    [InlineData("https://user:token@github.com/example/app.git", "https://github.com/example/app.git")]
    [InlineData("https://token@github.com/example/app.git", "https://github.com/example/app.git")]
    [InlineData("https://github.com/example/app.git", "https://github.com/example/app.git")]
    [InlineData("git@github.com:example/app.git", "git@github.com:example/app.git")]
    [InlineData("ssh://git@github.com/example/app.git", "ssh://git@github.com/example/app.git")]
    [InlineData(null, null)]
    public void OriginUrlNeverCarriesCredentials(string? url, string? expected)
        => Assert.Equal(expected, GitMetadata.WithoutCredentials(url));

    [Fact]
    public void FingerprintChangesWithAnythingABuildCanSee()
    {
        var fingerprint = Metadata.Fingerprint();

        Assert.Equal(fingerprint, (Metadata with { Tags = [.. Metadata.Tags] }).Fingerprint());
        Assert.NotEqual(fingerprint, (Metadata with { Head = new string('3', 40) }).Fingerprint());
        Assert.NotEqual(fingerprint, (Metadata with { Branch = null }).Fingerprint());
        Assert.NotEqual(fingerprint, (Metadata with { OriginUrl = null }).Fingerprint());
        Assert.NotEqual(fingerprint, (Metadata with { Tags = [] }).Fingerprint());
    }

    [Fact]
    public void PushTargetsTheWorkspaceRepositoryAndPrunesTags()
    {
        var args = GitMetadataMirror.BuildPushArgs("/src/app", Host("/home/dev/my app"));

        Assert.Contains("ssh://dev@build.example:2222/home/dev/my%20app/.git", args);
        Assert.Contains("--prune", args);
        Assert.Contains("--no-verify", args);
        Assert.Contains("refs/tags/*:refs/tags/*", args);
    }

    // The check has to come before `git init`, which would happily adopt an existing repository.
    [Fact]
    public void PrepareLeavesARepositoryItDidNotCreateAlone()
    {
        var script = GitMetadataMirror.BuildPrepareScript("/home/dev/app", Metadata);

        Assert.InRange(script.IndexOf("roam.mirror)\" != true", StringComparison.Ordinal), 0, script.IndexOf("git init", StringComparison.Ordinal));
        Assert.Contains("core.autocrlf input", script);
    }

    [Fact]
    public void FinishQuotesTheBranchAndMovesOnlyTheIndex()
    {
        var script = GitMetadataMirror.BuildFinishScript("/home/dev/app", Metadata);

        Assert.Contains("""'refs/heads/feature/it'"'"'s' 1111111111111111111111111111111111111111""", script);
        Assert.EndsWith("git read-tree HEAD", script);
        Assert.Contains("--no-deref HEAD 1111", GitMetadataMirror.BuildFinishScript("/home/dev/app", Metadata with { Branch = null }));
    }

    private static HostResolution Host(string workspace)
        => new("build", "build.example", "dev", 2222, null, [], null, workspace, "linux", IsLocal: false);
}
