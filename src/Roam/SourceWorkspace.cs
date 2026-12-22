using System.Text.Json;

namespace Roam;

// Small text files on a remote host. Implemented by SftpSyncTarget; faked in tests.
public interface IRemoteTextStore
{
    string? ReadText(string path);

    void WriteText(string path, string content);
}

// The record of what a build workspace holds, kept in the workspace itself.
//
// A manifest on the source host only knows what that checkout last sent. Any other checkout or
// profile that syncs to the same workspace makes it wrong: a same-size edit is skipped as unchanged,
// and files the other checkout added are never removed. Both produce a successful build of the wrong
// source. The workspace is the thing being described, so the description lives there.
public sealed class SourceWorkspaceManifestStore(IRemoteTextStore store, string workspace)
{
    public string ManifestPath { get; } = workspace.TrimEnd('/', '\\') + "/.roam/source-manifest.json";

    public SyncManifest? Load()
    {
        var json = store.ReadText(ManifestPath);
        if (string.IsNullOrWhiteSpace(json))
        {
            return null;
        }

        try
        {
            return JsonSerializer.Deserialize<SyncManifest>(json);
        }
        catch (JsonException)
        {
            // Unreadable means "contents unknown", which re-uploads everything.
            return null;
        }
    }

    public void Save(SyncManifest manifest)
        => store.WriteText(ManifestPath, JsonSerializer.Serialize(manifest));
}

public static class SourceWorkspacePlan
{
    // The baseline to diff against. A workspace last written by a roam that kept its record only on
    // the source host contributes the paths it owned, so stale files are still removed, but none of
    // its hashes, so every file is sent once.
    public static SyncManifest? Baseline(SyncManifest? recordedInWorkspace, SyncManifest? recordedOnSource, string buildHost, string workspace)
    {
        if (recordedInWorkspace is not null)
        {
            return recordedInWorkspace;
        }

        if (recordedOnSource is null
            || !string.Equals(recordedOnSource.BuildHost, buildHost, StringComparison.OrdinalIgnoreCase)
            || !string.Equals(recordedOnSource.Workspace, workspace, StringComparison.Ordinal))
        {
            return null;
        }

        return recordedOnSource with
        {
            Entries = recordedOnSource.Entries.Select(entry => entry with { ContentHash = null }).ToArray(),
        };
    }

    // True when a build that started from `expectedRevision` can still be trusted to contain its source.
    public static bool IsUndisturbed(string expectedRevision, SyncManifest? recordedInWorkspace)
        => string.Equals(recordedInWorkspace?.Revision, expectedRevision, StringComparison.Ordinal);
}
