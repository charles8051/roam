using Xunit;

namespace Roam.UnitTests;

public sealed class RemotePathsTests
{
    [Theory]
    [InlineData("~/.roam/src/App", "/home/dev", "/home/dev/.roam/src/App")]
    [InlineData("~/src/app/", "/home/dev/\n", "/home/dev/src/app")]
    [InlineData("~/apps/x", "C:\\Users\\dev", "C:/Users/dev/apps/x")]
    [InlineData("/opt/app", "/home/dev", "/opt/app")]
    [InlineData("~other/app", "/home/dev", "~other/app")]
    [InlineData("/data/~/app", "/home/dev", "/data/~/app")]
    public void ExpandHomeMakesHomeRelativePathsAbsolute(string path, string home, string expected)
        => Assert.Equal(expected, RemotePaths.ExpandHome(path, home));

    // `roam uninstall` removes deploy.path recursively, so these must be refused, not expanded.
    [Theory]
    [InlineData("~", true)]
    [InlineData("~/", true)]
    [InlineData("~/.", true)]
    [InlineData("~/..", true)]
    [InlineData("~/app", false)]
    [InlineData("~/.roam", false)]
    [InlineData("/home/dev", false)]
    public void RecognizesTheHomeDirectoryItself(string path, bool expected)
        => Assert.Equal(expected, RemotePaths.IsHomeItself(path));

    [Fact]
    public void DefaultBuildWorkspaceIsStableAndDistinctPerCheckout()
    {
        var first = RemotePaths.DefaultBuildWorkspace("App", "laptop", "/src/app");

        Assert.Matches("^~/\\.roam/src/App-[0-9a-f]{8}$", first);
        Assert.Equal(first, RemotePaths.DefaultBuildWorkspace("App", "LAPTOP", "/src/app/"));
        Assert.NotEqual(first, RemotePaths.DefaultBuildWorkspace("App", "laptop", "/src/app-worktree"));
        Assert.NotEqual(first, RemotePaths.DefaultBuildWorkspace("App", "desktop", "/src/app"));
    }
}
