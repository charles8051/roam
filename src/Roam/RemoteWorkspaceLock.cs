using System.Diagnostics;

namespace Roam;

// Makes roam runs that share a build workspace take turns, from sync-source until the publish output
// has been downloaded.
//
// Without it, source synced while another run is compiling is older than that run's output, so MSBuild
// skips it and the second run publishes the first run's binary.
//
// The lock is an flock held by a shell at the far end of an ssh connection. It has no state to clean
// up: when this process exits for any reason the connection closes, the shell sees end of input, and
// the lock is gone. A build host without flock (macOS, Windows) gets no lock; there, sync-artifacts
// still discards output if the workspace changed underneath the build.
public sealed class RemoteWorkspaceLock : IAsyncDisposable
{
    private const string Held = "roam-lock-held";
    private const string Waiting = "roam-lock-waiting";
    private const string Unsupported = "roam-lock-unsupported";

    private readonly Process? _process;
    private bool _disposed;

    private RemoteWorkspaceLock(Process? process) => _process = process;

    internal static string BuildScript(string workspace)
        => $"mkdir -p {ProcessRunner.ShellQuote(workspace.TrimEnd('/') + "/.roam")} && cd {ProcessRunner.ShellQuote(workspace.TrimEnd('/') + "/.roam")} || exit 1; "
            + $"command -v flock >/dev/null 2>&1 || {{ echo {Unsupported}; exit 0; }}; "
            + $"exec 9>lock; flock -n 9 || {{ echo {Waiting}; flock 9; }}; echo {Held}; cat >/dev/null";

    public static async Task<RemoteWorkspaceLock> AcquireAsync(SshHostResolver ssh, HostResolution buildHost, Action onWaiting, CancellationToken cancellationToken)
    {
        if (string.Equals(buildHost.Os, "windows", StringComparison.OrdinalIgnoreCase))
        {
            return new RemoteWorkspaceLock(null);
        }

        var startInfo = new ProcessStartInfo("ssh")
        {
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true,
        };
        foreach (var argument in ssh.BuildSshArgs(buildHost, BuildScript(buildHost.Workspace!)))
        {
            startInfo.ArgumentList.Add(argument);
        }

        var process = Process.Start(startInfo)
            ?? throw new RoamException(ExitCode.Sync, "sync-source", buildHost.Name, "could not start ssh to lock the build workspace");
        var held = new RemoteWorkspaceLock(process);
        try
        {
            var stdErr = process.StandardError.ReadToEndAsync(cancellationToken);
            while (await process.StandardOutput.ReadLineAsync(cancellationToken) is { } line)
            {
                switch (line.Trim())
                {
                    case Held:
                        return held;
                    case Unsupported:
                        await held.DisposeAsync();
                        return new RemoteWorkspaceLock(null);
                    case Waiting:
                        onWaiting();
                        break;
                }
            }

            throw new RoamException(ExitCode.Sync, "sync-source", buildHost.Name, $"could not lock workspace '{buildHost.Workspace}': {SshOutputLines.BestError(await stdErr, null) ?? "ssh closed the connection"}");
        }
        catch
        {
            await held.DisposeAsync();
            throw;
        }
    }

    public ValueTask DisposeAsync()
    {
        if (_disposed || _process is null)
        {
            return ValueTask.CompletedTask;
        }

        _disposed = true;
        try
        {
            // End of input releases the lock at once. Killing ssh is the same thing, less politely.
            _process.StandardInput.Close();
            if (!_process.WaitForExit(TimeSpan.FromSeconds(5)))
            {
                _process.Kill(entireProcessTree: true);
            }
        }
        catch (Exception ex) when (ex is InvalidOperationException or IOException)
        {
            // Already gone, and the lock with it.
        }

        _process.Dispose();
        return ValueTask.CompletedTask;
    }
}
