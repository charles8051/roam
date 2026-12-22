using Xunit;

namespace Roam.UnitTests;

public sealed class RemotePublishStagingTests : IDisposable
{
    // Stands in for the system temp directory, which holds other programs' files.
    private readonly string _temp = Directory.CreateTempSubdirectory("roam-staging-tests-").FullName;

    public RemotePublishStagingTests()
    {
        File.WriteAllText(Path.Combine(_temp, "someone-elses.txt"), "private");
        Directory.CreateDirectory(Path.Combine(_temp, "other"));
        File.WriteAllText(Path.Combine(_temp, "other", "file.txt"), "private");
    }

    public void Dispose() => Directory.Delete(_temp, recursive: true);

    // charles8051/roam#15: without flatten-publish the source root was the whole temp directory.
    [Theory]
    [InlineData(false, "publish/App.dll")]
    [InlineData(true, "App.dll")]
    public void SourceRootHoldsOnlyThePublishOutput(bool flattenPublish, string expected)
    {
        using var staging = RemotePublishStaging.Create(_temp);
        File.WriteAllText(Path.Combine(staging.PublishDirectory, "App.dll"), "app");

        var sourceRoot = RemotePublishStaging.SourceRoot(staging.PublishDirectory, flattenPublish);

        var files = Directory.GetFiles(sourceRoot, "*", SearchOption.AllDirectories)
            .Select(path => Path.GetRelativePath(sourceRoot, path).Replace('\\', '/'));
        Assert.Equal([expected], files);
    }

    // The deploy path takes the publish directory's name, so it has to be the same on every run.
    [Fact]
    public void ConcurrentRunsShareTheNameAndNotTheDirectory()
    {
        using var first = RemotePublishStaging.Create(_temp);
        using var second = RemotePublishStaging.Create(_temp);

        Assert.NotEqual(first.PublishDirectory, second.PublishDirectory);
        Assert.Equal("publish", Path.GetFileName(first.PublishDirectory));
        Assert.Equal("publish", Path.GetFileName(second.PublishDirectory));
    }

    [Fact]
    public void DisposeRemovesTheUniqueDirectoryAndNothingElse()
    {
        var staging = RemotePublishStaging.Create(_temp);
        File.WriteAllText(Path.Combine(staging.PublishDirectory, "App.dll"), "app");

        staging.Dispose();
        staging.Dispose();

        Assert.Empty(Directory.GetDirectories(_temp, "roam-publish-*"));
        Assert.True(File.Exists(Path.Combine(_temp, "someone-elses.txt")));
        Assert.True(File.Exists(Path.Combine(_temp, "other", "file.txt")));
    }
}
