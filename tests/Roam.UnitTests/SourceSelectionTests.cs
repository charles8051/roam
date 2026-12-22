using Xunit;

namespace Roam.UnitTests;

public sealed class SourceSelectionTests
{
    // A file deleted without `git rm` is still in the index. It has to drop out of the list, which is
    // what makes the sync remove it from the build host.
    [Fact]
    public async Task TrackedFileDeletedFromDiskIsLeftOut()
    {
        var root = Directory.CreateTempSubdirectory("roam-tracked-").FullName;
        try
        {
            await File.WriteAllTextAsync(Path.Combine(root, "kept one.cs"), "a");
            await File.WriteAllTextAsync(Path.Combine(root, "gone.cs"), "b");
            await GitAsync(root, "init", "--quiet");
            await GitAsync(root, "add", "-A");
            File.Delete(Path.Combine(root, "gone.cs"));

            var files = await RoamCommands.GetTrackedFilesAsync(root, CancellationToken.None);

            Assert.Equal("kept one.cs", Assert.Single(files).RelativePath);
        }
        finally
        {
            foreach (var file in Directory.EnumerateFiles(root, "*", SearchOption.AllDirectories))
            {
                File.SetAttributes(file, FileAttributes.Normal);
            }

            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public void UntrackedFilesAreNamedUpToALimit()
    {
        Assert.Equal("1 untracked file (a.cs)", RoamCommands.FormatUntrackedFiles(["a.cs"]));
        Assert.Equal(
            "7 untracked files (1, 2, 3, 4, 5, and 2 more)",
            RoamCommands.FormatUntrackedFiles(["1", "2", "3", "4", "5", "6", "7"]));
    }

    [Fact]
    public void WorkspaceLockScriptQuotesTheWorkspaceAndHoldsUntilInputEnds()
    {
        var script = RemoteWorkspaceLock.BuildScript("/home/dev/my app/");

        Assert.Contains("cd '/home/dev/my app/.roam'", script);
        Assert.EndsWith("cat >/dev/null", script);
    }

    private static async Task GitAsync(string root, params string[] arguments)
        => (await ProcessRunner.RunProcessAsync("git", ["-C", root, .. arguments])).EnsureSuccess("git failed");
}
