using System.IO.Hashing;
using System.Text;

namespace Roam;

// Pure path rules for remote hosts. SFTP and single-quoted shell arguments both treat `~` as an
// ordinary character, so a home-relative path has to be made absolute before either one sees it.
// Left alone, both agree on a directory literally named `~` inside the user's home.
public static class RemotePaths
{
    public static bool IsHomeRelative(string? path)
        => path is not null
            && (path == "~" || path.StartsWith("~/", StringComparison.Ordinal) || path.StartsWith("~\\", StringComparison.Ordinal));

    // True when the path names the home directory itself rather than something inside it.
    public static bool IsHomeItself(string? path)
        => IsHomeRelative(path) && path![1..].Trim('/', '\\', '.').Length == 0;

    public static string ExpandHome(string path, string home)
    {
        if (!IsHomeRelative(path))
        {
            return path;
        }

        var root = home.Trim().Replace('\\', '/').TrimEnd('/');
        var rest = path[1..].Replace('\\', '/').Trim('/');
        return rest.Length == 0 ? root : $"{root}/{rest}";
    }

    // One build workspace per checkout. Two git worktrees of the same project hold different source,
    // so sharing a directory on the build host would mix them.
    public static string DefaultBuildWorkspace(string projectName, string machineName, string workspaceRoot)
    {
        var identity = $"{machineName.ToUpperInvariant()}\0{workspaceRoot.Replace('\\', '/').TrimEnd('/')}";
        var hash = XxHash64.HashToUInt64(Encoding.UTF8.GetBytes(identity)).ToString("x16")[..8];
        return $"~/.roam/src/{projectName}-{hash}";
    }
}
