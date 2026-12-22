namespace Roam;

// Where a remote build's publish output sits on the source host between download and deploy.
//
// The output goes in a directory inside the unique one, never in the unique one itself. Without
// `flatten-publish`, sync-artifacts sends the parent of the publish directory, so that parent has to
// belong to this run. When it was the system temp directory, everything in it went to the target.
public sealed class RemotePublishStaging : IDisposable
{
    private readonly string _root;

    private RemotePublishStaging(string root)
    {
        _root = root;
        PublishDirectory = Path.Combine(root, "publish");
        Directory.CreateDirectory(PublishDirectory);
    }

    public string PublishDirectory { get; }

    public static RemotePublishStaging Create(string tempDirectory)
        => new(Path.Combine(tempDirectory, $"roam-publish-{Guid.NewGuid():N}"));

    // The directory whose contents sync-artifacts sends, for a local or a remote build.
    public static string SourceRoot(string publishDirectory, bool flattenPublish)
        => flattenPublish
            ? publishDirectory
            : Directory.GetParent(publishDirectory)?.FullName ?? publishDirectory;

    public void Dispose()
    {
        if (Directory.Exists(_root))
        {
            Directory.Delete(_root, recursive: true);
        }
    }
}
