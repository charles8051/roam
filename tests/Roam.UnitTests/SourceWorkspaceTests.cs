using CsCheck;
using Xunit;

namespace Roam.UnitTests;

public sealed class SourceWorkspaceTests
{
    private const string Workspace = "/home/dev/ws";

    [Fact]
    public void ManifestRoundTripsThroughTheWorkspace()
    {
        var files = new FakeTextStore();
        var store = new SourceWorkspaceManifestStore(files, Workspace + "/");

        Assert.Null(store.Load());
        store.Save(Manifest([new ManifestEntry("a.cs", 1, 2, "hash")]) with { Revision = "r1", GitMetadata = "g1" });

        Assert.Equal("/home/dev/ws/.roam/source-manifest.json", Assert.Single(files.Files).Key);
        var loaded = store.Load()!;
        Assert.Equal("r1", loaded.Revision);
        Assert.Equal("g1", loaded.GitMetadata);
        Assert.Equal(new ManifestEntry("a.cs", 1, 2, "hash"), Assert.Single(loaded.Entries));
    }

    [Fact]
    public void CorruptManifestMeansUnknownContents()
    {
        var files = new FakeTextStore();
        var store = new SourceWorkspaceManifestStore(files, Workspace);
        files.Files[store.ManifestPath] = "{ \"Schema\": 2, \"Entr";

        Assert.Null(store.Load());
    }

    [Fact]
    public void BaselinePrefersWhatTheWorkspaceRecords()
    {
        var inWorkspace = Manifest([new ManifestEntry("a.cs", 1, 0, "other checkout")]);
        var onSource = Manifest([new ManifestEntry("a.cs", 1, 0, "this checkout")]);

        Assert.Same(inWorkspace, SourceWorkspacePlan.Baseline(inWorkspace, onSource, "build", Workspace));
    }

    // Upgrading from a roam that recorded only on the source host: keep ownership, trust no hash.
    [Fact]
    public void BaselineFromSourceKeepsPathsAndDropsHashes()
    {
        var onSource = Manifest([new ManifestEntry("a.cs", 1, 0, "h"), new ManifestEntry("gone.cs", 1, 0, "h")]);

        var baseline = SourceWorkspacePlan.Baseline(null, onSource, "build", Workspace)!;

        Assert.Equal(["a.cs", "gone.cs"], baseline.Entries.Select(entry => entry.Path));
        Assert.All(baseline.Entries, entry => Assert.Null(entry.ContentHash));
    }

    [Theory]
    [InlineData("other", Workspace)]
    [InlineData("build", "/elsewhere")]
    public void BaselineIgnoresASourceRecordOfADifferentWorkspace(string buildHost, string workspace)
        => Assert.Null(SourceWorkspacePlan.Baseline(null, Manifest([new ManifestEntry("a.cs", 1, 0, "h")]), buildHost, workspace));

    [Fact]
    public void RevisionDetectsAnotherRun()
    {
        Assert.True(SourceWorkspacePlan.IsUndisturbed("mine", Manifest([]) with { Revision = "mine" }));
        Assert.False(SourceWorkspacePlan.IsUndisturbed("mine", Manifest([]) with { Revision = "theirs" }));
        Assert.False(SourceWorkspacePlan.IsUndisturbed("mine", null));
    }

    // Any number of checkouts taking turns in one workspace, with syncs that may die partway: after a
    // sync that completes, the workspace holds exactly that checkout's files. File contents all have
    // the same length, so only the recorded hashes can tell them apart.
    [Fact]
    public void CompletedSyncAlwaysLeavesExactlyTheSyncedCheckout()
    {
        var checkout = Gen.Dictionary(Gen.Int[0, 3].Select(i => $"{"abcd"[i]}.cs"), Gen.Int[0, 2].Select(i => $"v{i}"))[0, 4];
        var step = Gen.Select(checkout, Gen.OneOf(Gen.Const(int.MaxValue), Gen.Int[0, 3]), (files, failAfter) => (files, failAfter));

        step.Array[1, 6].Sample(steps =>
        {
            using var root = new TempDirectory();
            var remote = new FakeWorkspace();
            var store = new SourceWorkspaceManifestStore(remote, Workspace);
            for (var i = 0; i < steps.Length; i++)
            {
                var (files, failAfter) = steps[i];
                var source = root.Create($"checkout-{i}");
                foreach (var (name, content) in files)
                {
                    File.WriteAllText(Path.Combine(source, name), content);
                }

                remote.OperationsUntilFailure = failAfter;
                try
                {
                    var manifest = MetadataDiffSyncEngine.SyncAsync(
                        "demo", source, Workspace, SourceWorkspacePlan.Baseline(store.Load(), null, "build", Workspace), remote,
                        null, "build", null, Workspace, null, false, null, CancellationToken.None,
                        beforeTransfer: store.Save).GetAwaiter().GetResult();
                    store.Save(manifest);
                }
                catch (IOException)
                {
                    continue;
                }

                var held = remote.SourceFiles();
                if (held.Count != files.Count || files.Any(file => !held.TryGetValue(file.Key, out var content) || content != file.Value))
                {
                    return false;
                }
            }

            return true;
        }, iter: 200);
    }

    private static SyncManifest Manifest(IReadOnlyList<ManifestEntry> entries)
        => new(MetadataDiffSyncEngine.ManifestSchemaVersion, "demo", "demo", "build", null, Workspace, null, false, null, "2026-01-01T00:00:00Z", entries);

    private class FakeTextStore : IRemoteTextStore
    {
        public Dictionary<string, string> Files { get; } = new(StringComparer.Ordinal);

        public string? ReadText(string path) => Files.GetValueOrDefault(path);

        public void WriteText(string path, string content) => Files[path] = content;
    }

    private sealed class FakeWorkspace : FakeTextStore, ISyncTarget
    {
        public int OperationsUntilFailure { get; set; }

        public Dictionary<string, string> SourceFiles()
            => Files.Where(file => !file.Key.Contains("/.roam/", StringComparison.Ordinal))
                .ToDictionary(file => file.Key[(Workspace.Length + 1)..], file => file.Value, StringComparer.Ordinal);

        public Task<IReadOnlyList<RemoteFileEntry>> ListFilesAsync(string root, CancellationToken cancellationToken)
            => Task.FromResult<IReadOnlyList<RemoteFileEntry>>(
                SourceFiles().Select(file => new RemoteFileEntry(file.Key, file.Value.Length, DateTimeOffset.UnixEpoch)).ToArray());

        public Task UploadFileAsync(string localPath, string destinationPath, DateTimeOffset lastWriteTimeUtc, CancellationToken cancellationToken)
        {
            Step();
            Files[destinationPath] = File.ReadAllText(localPath);
            return Task.CompletedTask;
        }

        public Task DeleteFileAsync(string path, CancellationToken cancellationToken)
        {
            Step();
            Files.Remove(path);
            return Task.CompletedTask;
        }

        public void Dispose()
        {
        }

        private void Step()
        {
            if (OperationsUntilFailure-- <= 0)
            {
                throw new IOException("simulated connection loss");
            }
        }
    }

    private sealed class TempDirectory : IDisposable
    {
        private readonly DirectoryInfo _root = Directory.CreateTempSubdirectory("roam-source-workspace-");

        public string Create(string name) => _root.CreateSubdirectory(name).FullName;

        public void Dispose() => _root.Delete(recursive: true);
    }
}
