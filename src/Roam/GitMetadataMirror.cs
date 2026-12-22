using System.IO.Hashing;
using System.Text;

namespace Roam;

// What a build can learn from `.git` without looking at file contents.
public sealed record GitMetadata(string Head, string? Branch, string? OriginUrl, bool ConvertsLineEndings, IReadOnlyList<string> Tags)
{
    // Changes when any of it changes, so an unchanged checkout costs no push.
    public string Fingerprint()
    {
        var text = string.Join('\n', [Head, Branch ?? "", OriginUrl ?? "", ConvertsLineEndings.ToString(), .. Tags]);
        return XxHash64.HashToUInt64(Encoding.UTF8.GetBytes(text)).ToString("x16");
    }

    // A credential in the origin URL has no business on the build host.
    public static string? WithoutCredentials(string? url)
        => Uri.TryCreate(url, UriKind.Absolute, out var uri) && uri.Scheme is "http" or "https" && uri.UserInfo.Length > 0
            ? new UriBuilder(uri) { UserName = "", Password = "" }.Uri.AbsoluteUri
            : url;
}

// Copies commits and tags to the build workspace.
//
// Source sync sends only tracked files, and a build without `.git` is not the same build: tools such
// as MinVer fall back to a placeholder version, the commit id is missing from the informational
// version, and `ContinuousIntegrationBuild` cannot normalize source paths, so the workspace path is
// baked into every assembly and identical source built in two workspaces gives different bytes.
//
// Best effort: a build host without git still builds. A `.git` that roam did not create is never
// touched, since `workspace:` may name a real clone.
public sealed class GitMetadataMirror(SshHostResolver ssh)
{
    private const string Ready = "roam-git-ready";
    private const string Unmanaged = "roam-git-unmanaged";
    private const string Missing = "roam-git-missing";
    private const string SourceRef = "refs/roam/source";

    public static async Task<GitMetadata?> ReadAsync(string workspaceRoot, CancellationToken cancellationToken)
    {
        // The repository has to start where the workspace does, or commit paths and workspace paths
        // would not line up on the build host.
        var prefix = await GitAsync(workspaceRoot, ["rev-parse", "--show-prefix"], cancellationToken);
        var head = await GitAsync(workspaceRoot, ["rev-parse", "--verify", "HEAD"], cancellationToken);
        if (prefix is not "" || string.IsNullOrEmpty(head))
        {
            return null;
        }

        var branch = await GitAsync(workspaceRoot, ["symbolic-ref", "--quiet", "--short", "HEAD"], cancellationToken);
        var origin = await GitAsync(workspaceRoot, ["remote", "get-url", "origin"], cancellationToken);
        var autocrlf = await GitAsync(workspaceRoot, ["config", "--get", "core.autocrlf"], cancellationToken);
        var tags = await GitAsync(workspaceRoot, ["for-each-ref", "--format=%(objectname) %(refname)", "refs/tags"], cancellationToken);
        return new GitMetadata(
            head,
            string.IsNullOrEmpty(branch) ? null : branch,
            GitMetadata.WithoutCredentials(origin),
            autocrlf is "true" or "input",
            (tags ?? "").Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries));
    }

    // Returns null on success, or when there is deliberately nothing to do; otherwise the reason.
    public async Task<string?> PushAsync(string workspaceRoot, HostResolution buildHost, GitMetadata metadata, CancellationToken cancellationToken)
    {
        var prepared = await RunRemoteAsync(buildHost, BuildPrepareScript(buildHost.Workspace!, metadata), cancellationToken);
        if (prepared.StdOut.Contains(Unmanaged, StringComparison.Ordinal))
        {
            RoamLog.Event("git.mirror.skip", "build workspace has its own repository; leaving it alone", new Dictionary<string, object?>
            {
                ["host"] = buildHost.Name,
            });
            return null;
        }

        if (prepared.StdOut.Contains(Missing, StringComparison.Ordinal))
        {
            return "git is not installed there";
        }

        if (prepared.ExitCode != 0 || !prepared.StdOut.Contains(Ready, StringComparison.Ordinal))
        {
            return SshOutputLines.BestError(prepared.StdErr, prepared.StdOut) ?? $"git init exited {prepared.ExitCode}";
        }

        var environment = new Dictionary<string, string?>
        {
            ["GIT_SSH_COMMAND"] = "ssh " + string.Join(' ', ssh.BuildSshOptions(buildHost).Select(ProcessRunner.ShellQuote)),
            ["GIT_TERMINAL_PROMPT"] = "0",
        };
        var transferred = await ProcessRunner.RunProcessAsync(
            "git",
            BuildPushArgs(workspaceRoot, buildHost),
            environment: environment,
            cancellationToken: cancellationToken);
        if (transferred.ExitCode != 0)
        {
            return SshOutputLines.BestError(transferred.StdErr, transferred.StdOut) ?? $"git exited {transferred.ExitCode}";
        }

        var finished = await RunRemoteAsync(buildHost, BuildFinishScript(buildHost.Workspace!, metadata), cancellationToken);
        return finished.ExitCode == 0
            ? null
            : SshOutputLines.BestError(finished.StdErr, finished.StdOut) ?? $"git update-ref exited {finished.ExitCode}";
    }

    internal static IReadOnlyList<string> BuildPushArgs(string workspaceRoot, HostResolution buildHost)
        =>
        [
            "-C", workspaceRoot,
            // --prune drops tags deleted here, which would otherwise still decide the version there.
            // --no-verify keeps the developer's own pre-push hook out of a build.
            "push", "--quiet", "--force", "--prune", "--no-verify",
            $"ssh://{buildHost.User}@{FormatHost(buildHost.SshHost)}:{buildHost.Port}{EscapePath(buildHost.Workspace!)}/.git",
            $"HEAD:{SourceRef}",
            "refs/tags/*:refs/tags/*",
        ];

    internal static string BuildPrepareScript(string workspace, GitMetadata metadata)
        => $"cd {ProcessRunner.ShellQuote(workspace)} || exit 1; "
            + $"command -v git >/dev/null 2>&1 || {{ echo {Missing}; exit 0; }}; "
            + $"if [ -e .git ] && [ \"$(git config --local --get roam.mirror)\" != true ]; then echo {Unmanaged}; exit 0; fi; "
            + "git init --quiet && git config roam.mirror true && git config receive.shallowUpdate true "
            // Files arrive with this checkout's line endings and roam's idea of the executable bit.
            // Neither is an edit, so neither should make the tree look modified.
            + "&& git config core.fileMode false "
            + $"&& git config core.autocrlf {(metadata.ConvertsLineEndings ? "input" : "false")} && echo {Ready}";

    internal static string BuildFinishScript(string workspace, GitMetadata metadata)
    {
        string head;
        if (metadata.Branch is null)
        {
            head = $"git update-ref --no-deref HEAD {metadata.Head}";
        }
        else
        {
            var branch = ProcessRunner.ShellQuote($"refs/heads/{metadata.Branch}");
            head = $"git update-ref {branch} {metadata.Head} && git symbolic-ref HEAD {branch}";
        }

        var origin = metadata.OriginUrl is null
            ? "{ git config --unset-all remote.origin.url || true; }"
            : $"git config remote.origin.url {ProcessRunner.ShellQuote(metadata.OriginUrl)}";
        return $"cd {ProcessRunner.ShellQuote(workspace)} && {head} && {origin} && git read-tree HEAD";
    }

    private static string FormatHost(string host)
        => host.Contains(':') && !host.StartsWith('[') ? $"[{host}]" : host;

    // git unescapes the path of an ssh:// URL, so a space or a percent sign has to be escaped.
    private static string EscapePath(string path)
        => string.Join('/', path.TrimEnd('/').Split('/').Select(Uri.EscapeDataString));

    private Task<ProcessResult> RunRemoteAsync(HostResolution host, string script, CancellationToken cancellationToken)
        => ProcessRunner.RunProcessAsync("ssh", ssh.BuildSshArgs(host, script), cancellationToken: cancellationToken);

    private static async Task<string?> GitAsync(string workspaceRoot, IReadOnlyList<string> arguments, CancellationToken cancellationToken)
    {
        var result = await ProcessRunner.RunProcessAsync("git", ["-C", workspaceRoot, .. arguments], cancellationToken: cancellationToken);
        return result.ExitCode == 0 ? result.StdOut.Trim() : null;
    }
}
